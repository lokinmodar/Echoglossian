// <copyright file="DbEditorWindow.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Persistence;

namespace Echoglossian.DBManagerUI
{
  /// <summary>
  /// Main DB editor window orchestrating components.
  /// </summary>
  public class DbEditorWindow : IDisposable
  {
    private readonly IModel model;
    private readonly IPersistenceCoordinator persistence;
    private readonly Action<Notification> addNotification;
    private readonly DbMetadataCache metadata;
    private readonly DbSetAccessor setAccessor;
    private readonly CsvExporter csvExporter;
    private readonly DbToolbar toolbar;
    private readonly DbTableView tableView;
    private readonly EditModal editModal;

    private string? selectedTable;
    private int page = 0;
    private int pageSize = 20;

    private IList<object>? currentRows;
    private readonly IReadOnlyList<string> tableNames;
    private Task<PersistenceReadResult<List<object>>>? pendingPage;
    private Task<PersistenceWriteResult>? pendingWrite;
    private string? writeMessage;

    private readonly HashSet<int> selectedRowIndices = new();

    /// <summary>
    /// Controls whether the window is open and visible.
    /// </summary>
    public bool IsOpen = false;

    /// <summary>
    /// Gets the bounds captured during the most recent successful draw.
    /// </summary>
    internal RectangleF? LastWindowBounds { get; private set; }

    /// <summary>Initializes a database editor over the shared persistence coordinator.</summary>
    /// <param name="model">The initialized EF model.</param>
    /// <param name="persistence">The host's persistence coordinator.</param>
    /// <param name="addNotification">The optional host notification callback.</param>
    internal DbEditorWindow(
      IModel model,
      IPersistenceCoordinator persistence,
      Action<Notification>? addNotification = null)
    {
      this.model = model ?? throw new ArgumentNullException(nameof(model));
      this.persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
      this.addNotification = addNotification ??
        (static notification => NotificationManager.AddNotification(notification));
      this.metadata = new DbMetadataCache();
      this.setAccessor = new DbSetAccessor();
      this.csvExporter = new CsvExporter();

      this.toolbar = new DbToolbar(
        onReload: this.LoadRows,
        onPrev: () =>
        {
          this.page = Math.Max(0, this.page - 1);
          this.LoadRows();
        },
        onNext: () =>
        {
          this.page += 1;
          this.LoadRows();
        },
        onPageSizeChange: (sz) =>
        {
          this.pageSize = Math.Max(1, sz);
          this.page = 0;
          this.LoadRows();
        },
        onExportSelected: () => this.ExportCsv(selectedOnly: true),
        onExportPage: () => this.ExportCsv(selectedOnly: false),
        onDeleteSelected: this.BatchDeleteSelected);

      this.tableView = new DbTableView(
        getScalarProps: () => this.metadata.CurrentScalarProps,
        getRows: () => this.currentRows,
        getSelection: () => this.selectedRowIndices,
        onRowDoubleClick: this.OpenEditor);

      this.editModal = new EditModal(
        getScalarProps: () => this.metadata.CurrentScalarProps,
        getPkNames: () => this.metadata.CurrentPkNames,
        onSave: this.OnSaveEdit,
        onDelete: this.OnDeleteEdit);

      this.tableNames = this.model.GetEntityTypes()
        .Select(static type => type.ClrType.Name)
        .OrderBy(static name => name)
        .ToArray();
    }

    /// <summary>
    /// Discards pending UI results when the editor closes permanently.
    /// </summary>
    public void Dispose()
    {
      this.pendingPage = null;
      this.pendingWrite = null;
      this.IsOpen = false;
      this.editModal.Close();
    }

    /// <summary>
    /// Draws the window and its components.
    /// </summary>
    public void Draw()
    {
      if (!this.IsOpen)
      {
        return;
      }

      _ = this.PresentCompletedOperationsAsync();

      // Make first open fill the viewport work area (prevents wasted space).
      var vp = ImGui.GetMainViewport();
      ImGui.SetNextWindowPos(vp.WorkPos, ImGuiCond.FirstUseEver);
      ImGui.SetNextWindowSize(vp.WorkSize, ImGuiCond.FirstUseEver);

      if (!ImGui.Begin(Resources.EchoglossianDBEditor, ref this.IsOpen, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.MenuBar))
      {
        this.CaptureWindowBounds();
        ImGui.End();
        return;
      }

      this.DrawMenuBar();

      ImGui.Columns(2);

      using (ImRaii.Disabled(this.pendingWrite is not null))
      {
        using (var sidebar = ImRaii.Child("##DbTableList", new Vector2(240, -1), true))
        {
          if (sidebar)
          {
            foreach (var table in this.tableNames)
            {
              if (ImGui.Selectable(table, this.selectedTable == table) && this.selectedTable != table)
              {
                this.selectedTable = table;
                this.page = 0;
                this.LoadRows();
              }
            }
          }
        }

        ImGui.NextColumn();
        using var content = ImRaii.Child("##DbTableContent", new Vector2(-1, -1), true);
        if (content)
        {
          if (this.selectedTable == null)
          {
            ImGui.Text(Resources.SelectATableToViewItsRecords);
          }
          else
          {
            this.toolbar.Draw(title: $"{Resources.Table}: {this.selectedTable}", page: this.page, pageSize: this.pageSize);
            ImGui.Separator();
            this.tableView.Draw();
          }
        }
      }

      ImGui.Columns(1);
      this.editModal.Draw(this.pendingWrite is not null);

      this.CaptureWindowBounds();
      ImGui.End();
    }

    /// <summary>
    /// Captures the current DB manager window bounds for screenshot cropping.
    /// </summary>
    private void CaptureWindowBounds()
    {
      this.LastWindowBounds = new RectangleF(
        ImGui.GetWindowPos().X,
        ImGui.GetWindowPos().Y,
        ImGui.GetWindowSize().X,
        ImGui.GetWindowSize().Y);
    }

    /// <summary>
    /// Opens the DB manager window and selects the requested table when it exists.
    /// </summary>
    /// <param name="tableName">The table name to select.</param>
    public void OpenAndSelectTable(string tableName)
    {
      this.IsOpen = true;
      if (this.pendingWrite is not null)
      {
        return;
      }

      var matchedTable = DbTableNameMatcher.Match(this.tableNames, tableName);
      if (matchedTable == null)
      {
        return;
      }

      this.selectedTable = matchedTable;
      this.page = 0;
      this.LoadRows();
    }

    /// <summary>Gets the completion for the most recently requested page.</summary>
    internal Task PendingPageLoad => this.pendingPage ?? Task.CompletedTask;

    /// <summary>Gets the completion for the editor's pending transaction.</summary>
    internal Task PendingWrite => this.pendingWrite ?? Task.CompletedTask;

    /// <summary>Queues a detached page and clears the previous selection.</summary>
    private void LoadRows()
    {
      this.selectedRowIndices.Clear();
      this.metadata.Clear();
      this.editModal.Close();
      this.currentRows = null;
      this.pendingPage = null;

      var entityType = this.model.GetEntityTypes()
        .FirstOrDefault(type => type.ClrType.Name == this.selectedTable);
      if (entityType is null)
      {
        return;
      }

      this.metadata.Cache(entityType);
      var rowType = entityType.ClrType;
      var skip = this.page * this.pageSize;
      var take = this.pageSize;
      _ = this.persistence.TryScheduleRead(
          CreateEditorKey("page"),
          PersistencePriority.Interactive,
          (context, token) => ((IQueryable)this.setAccessor.GetDbSet(context, rowType))
            .Cast<object>()
            .AsNoTracking()
            .Skip(skip)
            .Take(take)
            .ToListAsync(token),
          publish: null,
          out this.pendingPage);
    }

    /// <summary>Presents terminal results only. Each task is already complete before it is awaited.</summary>
    /// <returns>A task completed after the available UI results are presented.</returns>
    internal async Task PresentCompletedOperationsAsync()
    {
      if (this.pendingWrite is { IsCompleted: true } write)
      {
        this.pendingWrite = null;
        var result = await write.ConfigureAwait(false);
        if (result.Status is PersistenceCompletionStatus.Succeeded or PersistenceCompletionStatus.Unchanged)
        {
          this.ShowDatabaseNotification(this.writeMessage!);
          this.LoadRows();
        }
        else
        {
          PluginRuntimeLog.Error($"[DbEditorWindow] Write failed ({result.Status}): {result.Error}");
        }

        this.writeMessage = null;
      }

      if (this.pendingPage is { IsCompleted: true } read)
      {
        this.pendingPage = null;
        var result = await read.ConfigureAwait(false);
        if (result.Status == PersistenceCompletionStatus.Succeeded && result.Value is { } rows)
        {
          this.currentRows = rows;
          this.ShowDatabaseNotification(rows.Count == 0
            ? Resources.NoRecordsFoundInThisTable
            : this.SafeFormat(Resources.LoadedNRecords, rows.Count));
        }
        else
        {
          PluginRuntimeLog.Error($"[DbEditorWindow] Read failed ({result.Status}): {result.Error}");
        }
      }
    }

    /// <summary>Reports a completed database operation through the host.</summary>
    /// <param name="message">The localized message.</param>
    private void ShowDatabaseNotification(string message)
    {
      this.addNotification(new Notification
      {
        Content = message,
        Title = Resources.Name,
        Icon = NotificationUtilities.ToNotificationIcon(FontAwesomeIcon.Database),
      });
    }

    /// <summary>
    /// Opens the edit modal for a given entity.
    /// </summary>
    /// <param name="entity">Entity instance.</param>
    private void OpenEditor(object entity)
    {
      PluginRuntimeLog.Debug($"[DbEditorWindow] Opening editor for type={entity.GetType().Name}");
      this.editModal.Open(entity);
    }

    /// <summary>Queues updates to the scalar properties edited by the user.</summary>
    /// <param name="entity">The detached row originally shown.</param>
    /// <param name="changes">The captured scalar edits.</param>
    internal void OnSaveEdit(object entity, IReadOnlyDictionary<string, object?> changes)
    {
      var capturedChanges = changes.ToDictionary(StringComparer.Ordinal);
      this.QueueWrite(entity.GetType(), [this.CaptureKey(entity)], capturedChanges, Resources.RecordSaved);
    }

    /// <summary>Queues deletion of one row.</summary>
    /// <param name="entity">The row selected in the edit modal.</param>
    internal void OnDeleteEdit(object entity)
    {
      this.QueueWrite(entity.GetType(), [this.CaptureKey(entity)], changes: null, Resources.RecordDeleted);
    }

    /// <summary>Queues deletion of all selected rows in one transaction.</summary>
    private void BatchDeleteSelected()
    {
      if (this.currentRows is not { Count: > 0 } rows)
      {
        return;
      }

      var keys = this.selectedRowIndices
        .Where(index => index >= 0 && index < rows.Count)
        .Select(index => this.CaptureKey(rows[index]))
        .ToArray();
      if (keys.Length > 0)
      {
        this.QueueWrite(rows[0].GetType(), keys, changes: null, this.SafeFormat(Resources.DeletedNRecords, keys.Length));
      }
    }

    /// <summary>Copies a key in EF model order so the writer owns no UI entity.</summary>
    /// <param name="entity">The detached row.</param>
    /// <returns>The captured primary-key values.</returns>
    private object?[] CaptureKey(object entity)
    {
      var key = this.model.FindEntityType(entity.GetType())?.FindPrimaryKey()
        ?? throw new InvalidOperationException("The selected record has no primary key.");
      return key.Properties.Select(property => property.PropertyInfo!.GetValue(entity)).ToArray();
    }

    /// <summary>Applies edits or deletes by key in the shared writer's transaction.</summary>
    /// <param name="rowType">The entity CLR type.</param>
    /// <param name="keys">The detached primary keys.</param>
    /// <param name="changes">Scalar updates, or null to delete the rows.</param>
    /// <param name="message">The localized success message.</param>
    private void QueueWrite(
      Type rowType,
      object?[][] keys,
      IReadOnlyDictionary<string, object?>? changes,
      string message)
    {
      if (this.pendingWrite is not null)
      {
        return;
      }

      var request = new PersistenceWriteRequest(
          CreateEditorKey("write"),
          PersistencePriority.Interactive,
          async (context, token) =>
          {
            var changed = false;
            foreach (var key in keys)
            {
              var row = await context.FindAsync(rowType, key, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("A selected record no longer exists.");
              if (changes is null)
              {
                context.Remove(row);
                changed = true;
                continue;
              }

              var entry = context.Entry(row);
              foreach (var (name, value) in changes)
              {
                var property = entry.Property(name);
                if (!Equals(property.CurrentValue, value))
                {
                  property.CurrentValue = value;
                  changed = true;
                }
              }
            }

            return new PersistenceWriteMutation(changed);
          },
          static () => { });
      this.writeMessage = message;
      _ = this.persistence.TryScheduleWrite(request, out this.pendingWrite);
    }

    /// <summary>Creates a key for one explicit request without joining an older page.</summary>
    /// <param name="operation">The operation type.</param>
    /// <returns>The editor request key.</returns>
    private static PersistenceWorkKey CreateEditorKey(string operation) =>
      new($"db-editor-{operation}", Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Exports CSV (selected or page) to clipboard.
    /// </summary>
    /// <param name="selectedOnly">True for selected, false for page.</param>
    private void ExportCsv(bool selectedOnly)
    {
      if (this.currentRows == null || this.currentRows.Count == 0 || this.metadata.CurrentScalarProps == null)
      {
        return;
      }

      List<object> rows = selectedOnly
        ? this.selectedRowIndices.Where(i => i >= 0 && i < this.currentRows.Count).Select(i => this.currentRows[i]).ToList()
        : this.currentRows.ToList();

      if (rows.Count == 0)
      {
        return;
      }

      try
      {
        string csv = this.csvExporter.BuildCsv(rows, this.metadata.CurrentScalarProps);
        ImGui.SetClipboardText(csv);
        PluginRuntimeLog.Debug($"[DbEditorWindow] CSV copied to clipboard ({rows.Count} row(s)).");
        this.addNotification(new Notification
        {
          Content = this.SafeFormat(Resources.CopiedNRecordsToClipboard, rows.Count),
          Title = Resources.Name,
          Icon = NotificationUtilities.ToNotificationIcon(FontAwesomeIcon.Clipboard),
        });
      }
      catch (Exception ex)
      {
        PluginRuntimeLog.Error($"[DbEditorWindow] CSV export failed: {ex}");
      }
    }

    /// <summary>
    /// Draws menu bar (Help).
    /// </summary>
    private void DrawMenuBar()
    {
      if (ImGui.BeginMenuBar())
      {
        if (ImGui.BeginMenu(Resources.Help))
        {
          ImGui.MenuItem(Resources.TipDoubleClickARowToEdit);
          ImGui.MenuItem(Resources.CSVExportCopiesToClipboard);
          ImGui.EndMenu();
        }

        ImGui.EndMenuBar();
      }
    }

    /// <summary>
    /// Formats a resource string safely; falls back to raw text on error.
    /// </summary>
    /// <param name="format">Resource format string.</param>
    /// <param name="args">Arguments.</param>
    /// <returns>Formatted string, or the original format on error.</returns>
    private string SafeFormat(string format, params object[] args)
    {
      try
      {
        return string.Format(CultureInfo.CurrentUICulture, format, args);
      }
      catch (FormatException ex)
      {
        PluginRuntimeLog.Error($"[DbEditorWindow] Bad resource format: \"{format}\". {ex}");
        return format;
      }
    }
  }
}


