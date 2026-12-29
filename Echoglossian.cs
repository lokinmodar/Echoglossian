// <copyright file="Echoglossian.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.LocalizationPackages;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Persistence;
using Echoglossian.PluginRuntime.Startup;
using Echoglossian.PluginUI.Runtime;
using Echoglossian.Translators.Capabilities;

namespace Echoglossian;

/// <summary>
///     Represents the Echoglossian plugin, which provides translation services and
///     UI enhancements for Dalamud-based applications. This class integrates
///     various plugin services and manages translation operations for different UI
///     components.
/// </summary>
/// <remarks>
///     The Echoglossian class is responsible for initializing and managing
///     the plugin's configuration, handling commands, and registering UI overlays
///     and translation handlers. It uses several Dalamud services to interact
///     with the game client and perform translations. Ensure that all required
///     services are properly initialized before using this class.
/// </remarks>
public partial class Echoglossian : IAsyncDalamudPlugin
{
  /// <summary>
  /// The command used to invoke the plugin config UI.
  /// </summary>
  private const string SlashCommand = "/eglo";

  private const string DBManagerWindowCommand = "/eglodbmanager";

  private const string TranslatorDebuggerWindowCommand = "/eglotranslatordebugger";

#if DEBUG
  private const string AddonProbeCommand = "/egloaddonprobe";

  private const string QuestProbeCommand = "/egloquestprobe";

  private const string TooltipRegisterLoggingCommand =
      "/eglotooltipregisterlogging";
#endif

  /// <summary>
  /// The language ID to translate to.
  /// </summary>
  public static int LanguageInt = 28;

  /// <summary>
  /// The font size for the plugin's UI elements.
  /// </summary>
  private static int fontSize = 24;

  /// <summary>
  /// The chosen translation engine.
  /// </summary>
  public static int ChosenTransEngine;

  /// <summary>
  /// The name of the chosen translation engine.
  /// </summary>
  private static string transEngineName;

  /// <summary>
  /// Holds the languages dictionary for the plugin.
  /// </summary>
  public static Dictionary<int, LanguageInfo> LangDict;

  /// <summary>
  /// Holds the main text for glyph range configuration.
  /// </summary>
  public static UINewFontHandler UINewFontHandler;

  /// <summary>
  /// Holds the database editor window instance.
  /// </summary>
  private DbEditorWindow? dbEditorWindow;
  private IModel dbEditorModel = null!;

  /// <summary>
  /// Holds the translator debugger and metrics window instance.
  /// </summary>
  private TranslatorMetricsWindow? translatorMetricsWindow;

  /// <summary>
  /// Holds the currently active addon structure probe watch, if any.
  /// </summary>
#if DEBUG
  private AddonStructureProbe.AddonStructureProbeWatch? addonProbeWatch;

  private readonly List<AddonStructureProbe.AddonStructureProbeWatch>
      addonManagedProbeWatches = [];

  private bool autoAddonProbeStartedForCurrentLogin;
  private bool autoAddonProbeSuppressedUntilLogout;
  private bool autoAddonProbeWasLoggedIn;
#endif

  /// <summary>
  /// Holds the sanitizer instance for cleaning up text input.
  /// </summary>
  public static Sanitizer Sanitizer;

  /// <summary>
  ///     Provides access to the translation service for converting text between
  ///     different languages.
  /// </summary>
  /// <remarks>
  ///     This static field holds an instance of the
  ///     <see cref="TranslationService" /> class, which can be used to perform
  ///     language translations. Ensure that the service is properly initialized
  ///     before use.
  /// </remarks>
  public static TranslationService TranslationService;

  /// <summary>
  /// The directory where the plugin's configuration files are stored.
  /// </summary>
  public static string ConfigDirectory;

  /// <summary>Gets the lifetime-owned local package manager shared by the settings and Framework callbacks.</summary>
  internal LocalizationPackageRuntime? PackageManager { get; private set; }

  private IDalamudTextureWrap choiceImage = null!;

  private Config configuration = null!;

  private readonly Func<string?> getSystemUiLocale;
  private IDalamudTextureWrap cutsceneChoiceImage = null!;
  private IDalamudTextureWrap logo = null!;
  private ConfigurationSaveCoordinator configurationSaveCoordinator = null!;
  private TranslationActivationCoordinator translationActivationCoordinator = null!;
  private QueuedTranslationBroker queuedTranslationBroker;
  private PersistenceCoordinator? persistenceCoordinator;
  private readonly QuestPlateRuntimeCache questPlateRuntimeCache = new();
  private QuestPlatePersistenceWriter? questPlatePersistenceWriter;
  private ReferenceTextPersistenceWriter? referenceTextPersistenceWriter;
  private ActionItemTooltipPersistenceWriter? actionItemTooltipPersistenceWriter;
  private DialoguePersistenceWriter? dialoguePersistenceWriter;
  private UiSurfacePersistenceWriter? uiSurfacePersistenceWriter;

  private GameWindowPersistenceWriter? gameWindowPersistenceWriter;
  private StringArrayDataPersistenceWriter? stringArrayDataPersistenceWriter;

  private Task? gameWindowPreloadTask;
  private Task? stringArrayDataPreloadTask;
  private Task? uiSurfacePreloadTask;
  private Task? translationFailurePreloadTask;
  private Task? capabilityPreloadTask;
  private TranslationFailurePersistenceWriter? translationFailurePersistenceWriter;
  private LlmCapabilityPersistenceWriter? capabilityPersistenceWriter;
  private Task? persistenceCompletionTask;
  private HoverTooltipManager hoverTooltipManager = null!;
  private RtlTexturePresentationService rtlTexturePresentationService = null!;
  private readonly PluginStartupAudit startupAudit = new();
  private TranslationOverlayRenderer translationOverlayRenderer = null!;
  private DalamudUiFontRuntime uiFontRuntime = null!;

  private IDalamudTextureWrap pixImage = null!;
  private IDalamudTextureWrap cryptoImage = null!;

  private bool pluginAssetsState;
  private QuestToastRuntime questToastRuntime;
  private NamePlateTranslationRuntime namePlateTranslationRuntime;
  private ToastGuiCaptureRuntime toastGuiCaptureRuntime;
  private ToastGuiSupportedToastRuntime toastGuiSupportedToastRuntime;
  private IDalamudTextureWrap talkImage = null!;
  private static Echoglossian? activeInstance;
  private string? addonHandlerRegistrationSignature;
  private readonly object runtimeTranslationFailureNotificationLock = new();
  private readonly Dictionary<string, DateTime> runtimeTranslationFailureNotificationTimes =
      new(StringComparer.Ordinal);
  private string? namePlatePresentationSignature;
  private string? structuredDialogueGlossaryRuntimeSignature;
  private string? translationActivationBlockedNotificationSignature;
  private string? translationRuntimeSignature;
  private bool translationRefreshRestoreApplied;
  private bool runtimeConfigurationDirty;
  private bool runtimeConfigurationReady;
  private readonly Func<Action, CancellationToken, Task> dispatchFramework;
  private readonly Lazy<Task> disposal;
  private readonly object brokerLifecycleGate = new();
  private readonly List<Task> retiredBrokerDrains = [];
  private bool brokerShutdownStarted;
  private bool ownsPluginLifetime;
  private bool frameworkSetupStarted;

  private AtkTextNodeBufferWrapper atkTextNodeBufferWrapper;

  /// <summary>
  /// Tggle the configuration UI visibility.
  /// </summary>
  private bool config;

  /// <summary>
  /// The language code to translate to.
  /// </summary>
  public string LangToTranslateTo = string.Empty;

  /// <summary>
  ///     List of registered addon handlers for the plugin.
  /// </summary>
  private List<(string AddonName, IAddonTranslationHandler Handler)>
      registeredAddonHandlers;

  /// <summary>
  ///     Initializes a new instance of the <see cref="Echoglossian" /> class.
  /// </summary>
  public Echoglossian()
      : this(static (action, cancellationToken) =>
          FrameworkInterface.IsInFrameworkUpdateThread ||
          FrameworkInterface.IsFrameworkUnloading
              ? FrameworkInterface.RunOnFrameworkThread(action)
              : FrameworkInterface.RunOnTick(action, cancellationToken: cancellationToken))
  {
  }

  /// <summary>Initializes the plugin with a framework dispatcher supplied by its host.</summary>
  /// <param name="dispatchFramework">Schedules a game-thread operation.</param>
  /// <param name="getSystemUiLocale">An optional host-supplied display language source.</param>
  internal Echoglossian(
      Func<Action, CancellationToken, Task> dispatchFramework,
      Func<string?>? getSystemUiLocale = null)
  {
    this.dispatchFramework = dispatchFramework;
    this.getSystemUiLocale = getSystemUiLocale ?? PluginCultureLocaleHelper.GetWindowsDisplayLanguage;
    this.disposal = new Lazy<Task>(this.DisposeWithDeadlineAsync);
  }

  /// <inheritdoc />
  public async Task LoadAsync(CancellationToken cancellationToken)
  {
    cancellationToken.ThrowIfCancellationRequested();
    await PluginShutdownGate.EnterAsync(cancellationToken).ConfigureAwait(false);
    this.ownsPluginLifetime = true;
    cancellationToken.ThrowIfCancellationRequested();
    var persistedConfig = PluginInterface.GetPluginConfig() as Config;
    this.configuration = persistedConfig ?? new Config();
    var normalizedPluginCulture = PluginCultureLocaleHelper.NormalizePersistedCultureName(
        this.configuration.DefaultPluginCulture);
    var pluginCultureChanged = !string.Equals(
        this.configuration.DefaultPluginCulture,
        normalizedPluginCulture,
        StringComparison.Ordinal);
    this.configuration.DefaultPluginCulture = normalizedPluginCulture;
    PluginCultureLocaleHelper.ApplyCulture(normalizedPluginCulture, this.getSystemUiLocale);
    var loadedConfigVersion = this.configuration.Version;
    var currentConfigVersion = new Config().Version;
    ConfigDirectory = PluginInterface.GetPluginConfigDirectory() +
                      Path.DirectorySeparatorChar;
    var configurationHost = PluginInterface;
    this.configurationSaveCoordinator = new ConfigurationSaveCoordinator(
        (snapshot, token) => PersistPluginConfigurationSnapshotAsync(configurationHost, snapshot, token),
        this.ObserveConfigurationSaveFailure);
    activeInstance = this;
    if (persistedConfig == null)
    {
      SaveConfig(this.configuration);
    }

    Sanitizer = PluginInterface.Sanitizer as Sanitizer;

    LanguageEngineSupport.ApplySupportTo(this.languagesDictionary);

    var contextFactory = new EchoglossianDbContextRuntimeFactory(ConfigDirectory);
    await this.PrepareDatabaseAsync(contextFactory, cancellationToken).ConfigureAwait(false);
    this.PackageManager = new LocalizationPackageRuntime(
        new LocalizationPackageStore(ConfigDirectory),
        CapturePackageSource,
        static async (path, token) =>
            (await DManager.GetFileAsync<Lumina.Data.FileResource>(path, token).ConfigureAwait(false))?.Data);
    await this.PackageManager.LoadAsync(cancellationToken).ConfigureAwait(false);

    AssetsManager.AssetsPath =
        $"{PluginInterface.AssemblyLocation.DirectoryName}{Path.DirectorySeparatorChar}Font{Path.DirectorySeparatorChar}";
    AssetsManager.AssetFiles =
        [
            "NotoSansCJKhk-Regular.otf",
            "NotoSansCJKjp-Regular.otf",
            "NotoSansCJKkr-Regular.otf",
            "NotoSansCJKsc-Regular.otf",
            "NotoSansCJKtc-Regular.otf",
            "NotoSansCanadianAboriginal-Regular.ttf",
            "NotoSansEthiopic-Medium.ttf",
            "NotoSansNKo-Regular.ttf",
            "NotoSansOlChiki-Regular.ttf",
            "NotoSansThaana-Medium.ttf",
            "NotoSerifTibetan-Regular.ttf",
        ];

    var complementaryFontPaths = UiFontFileNames.ResolveComplementaryPaths(
        PluginInterface.AssemblyLocation.DirectoryName!);
    ComplementaryFont3FilePath = complementaryFontPaths[0];
    ComplementaryFont4FilePath = complementaryFontPaths[1];
    ComplementaryFont5FilePath = complementaryFontPaths[2];
    ComplementaryFont6FilePath = complementaryFontPaths[3];
    ComplementaryFont7FilePath = complementaryFontPaths[4];

    this.configuration.PluginVersion =
        ResolvePluginVersion() ?? this.configuration.PluginVersion;
    if (this.configuration.Version < 5)
    {
      this.FixConfig();
    }

    this.MigrateOverlayStyleSettings();
    this.MigrateOverlayDisplayModes();
    this.MigrateToastPlacementSettings();
    this.MigrateGameMainMenuTranslationSettings();
    this.MigrateTranslationEngineSelection(loadedConfigVersion);
    var normalizedTooltipSettings =
        this.configuration.NormalizeNativeReplacementDiacriticsSettings();
    normalizedTooltipSettings |= this.configuration
        .NormalizeStructuredTooltipPresentationSettings();
    if (normalizedTooltipSettings || pluginCultureChanged)
    {
      SaveConfig(this.configuration);
    }

    this.EnsureConfigDefaultsPersistedForMissingKeys();

    var languagePolicyChanged =
        this.configuration.UnsupportedLanguage !=
        LanguagePresentationPolicy.IsUnsupportedLanguage(this.configuration.Lang) ||
        this.configuration.OverlayOnlyLanguage !=
        LanguagePresentationPolicy.RequiresOverlayOnly(this.configuration.Lang);
    var selectedLanguage = TargetLanguageRuntimeState.Synchronize(
        this.configuration,
        this.languagesDictionary);
    if (languagePolicyChanged)
    {
      SaveConfig(this.configuration);
    }

    AssetsManager.RefreshPluginAssetsState(selectedLanguage);
    this.configuration.PluginAssetsDownloaded = AssetsManager.PluginAssetsDownloaded;

    this.pluginAssetsState = this.configuration.PluginAssetsDownloaded;

    PluginRuntimeLog.Debug(
        $"Assets state config: {this.configuration.PluginAssetsDownloaded}");
    PluginRuntimeLog.Debug($"Assets state var: {this.pluginAssetsState}");

    if (!this.pluginAssetsState &&
        AssetsManager.RequiresDownloadedAssets(selectedLanguage))
    {
      AssetsManager.PluginAssetsChecker(selectedLanguage);
    }

    this.EnforceTranslationActivationConstraints();

    this.pixImage = await TextureProvider.CreateFromImageAsync(
        Resources.pix, cancellationToken: cancellationToken).ConfigureAwait(false);
    this.cryptoImage = await TextureProvider.CreateFromImageAsync(
        Resources.crypto, cancellationToken: cancellationToken).ConfigureAwait(false);
    this.choiceImage = await TextureProvider.CreateFromImageAsync(
        Resources.choice, cancellationToken: cancellationToken).ConfigureAwait(false);
    this.cutsceneChoiceImage = await TextureProvider.CreateFromImageAsync(
        Resources.cutscenechoice, cancellationToken: cancellationToken).ConfigureAwait(false);
    this.talkImage = await TextureProvider.CreateFromImageAsync(
        Resources.prttws, cancellationToken: cancellationToken).ConfigureAwait(false);
    this.logo = await TextureProvider.CreateFromImageAsync(
        Resources.logo, cancellationToken: cancellationToken).ConfigureAwait(false);

    this.LangToTranslateTo = selectedLanguage.Code;
    this.RefreshStructuredDialogueGlossaryRuntime();
    await this.dispatchFramework(
        () =>
        {
          cancellationToken.ThrowIfCancellationRequested();
          this.InitializeFrameworkRuntime(loadedConfigVersion, currentConfigVersion);
        },
        cancellationToken).ConfigureAwait(false);
  }

  /// <summary>Registers callbacks and creates framework-owned resources after preload.</summary>
  /// <param name="loadedConfigVersion">The configuration version read from disk.</param>
  /// <param name="currentConfigVersion">The configuration version supported by the plugin.</param>
  private void InitializeFrameworkRuntime(int loadedConfigVersion, int currentConfigVersion)
  {
    this.frameworkSetupStarted = true;
    this.PackageManager?.Refresh(
        this.configuration, RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(this.configuration.Lang));
    CommandManager.AddHandler(
        SlashCommand,
        new CommandInfo(this.Command)
        {
          HelpMessage = Resources.HelpMessage,
        });

    CommandManager.AddHandler(DBManagerWindowCommand, new CommandInfo(this.OnEgloDbEditorCommand)
    {
      HelpMessage = Resources.OpensTheEchoglossianDBEditor
    });
    CommandManager.AddHandler(
        TranslatorDebuggerWindowCommand,
        new CommandInfo(this.OnEgloTranslatorDebuggerCommand)
        {
          HelpMessage = Resources.OpensTheTranslatorDebuggerAndMetricsWindow,
        });

#if DEBUG
    CommandManager.AddHandler(
        AddonProbeCommand,
        new CommandInfo(this.OnEgloAddonProbeCommand)
        {
          HelpMessage = Resources.AddonProbeHelpMessage,
        });

    CommandManager.AddHandler(
        QuestProbeCommand,
        new CommandInfo(this.OnEgloQuestProbeCommand)
        {
          HelpMessage = Resources.QuestProbeHelpMessage,
        });

    CommandManager.AddHandler(
        TooltipRegisterLoggingCommand,
        new CommandInfo(this.OnEgloTooltipRegisterLoggingCommand)
        {
          HelpMessage = Resources.TooltipRegisterLoggingHelpMessage,
        });
#endif

    this.startupAudit.Mark(PluginStartupStage.CommandHandlersRegistered);

    PluginInterface.UiBuilder.DisableCutsceneUiHide =
        this.configuration.ShowInCutscenes;

    PluginInterface.UiBuilder.OpenMainUi += this.ConfigWindow;
    PluginInterface.UiBuilder.OpenConfigUi += this.ConfigWindow;
    this.TryShowConfigVersionUpgradeNotification(
        loadedConfigVersion,
        currentConfigVersion);

    fontSize = this.configuration.FontSize;

    MountFontPaths();

    UINewFontHandler = new UINewFontHandler(this.configuration);
    this.rtlTexturePresentationService = new RtlTexturePresentationService(
        this.configuration,
        TextureProvider);
    this.uiFontRuntime = new DalamudUiFontRuntime(UINewFontHandler);
    this.translationOverlayRenderer = new TranslationOverlayRenderer(
        this.configuration,
        this.uiFontRuntime,
        this.rtlTexturePresentationService);

    this.RebuildTranslationServiceSafely();

    this.queuedTranslationBroker = new QueuedTranslationBroker(
        (TransEngines)this.configuration.ChosenTransEngine,
        message => PluginRuntimeLog.Warning(message),
        message => PluginRuntimeLog.Error(message));
    this.hoverTooltipManager = new HoverTooltipManager(
        this.configuration,
        UINewFontHandler,
        this.rtlTexturePresentationService,
        CaptureRichOriginalTextPresentation);
    this.translationActivationCoordinator = new TranslationActivationCoordinator(
        this.configuration,
        () => TranslationActivationGuard.GetBlockReason(
            this.configuration,
            SelectedLanguage),
        SaveConfig,
        action => FrameworkInterface.RunOnFrameworkThread(() =>
        {
          if (!Volatile.Read(ref this.brokerShutdownStarted))
          {
            action();
          }
        }),
        this.DisableTranslationRuntime,
        this.EnableTranslationRuntime,
        () => this.ApplyPendingRuntimeConfigurationChanges(refreshPresentation: true),
        exception => PluginRuntimeLog.Error(
            "TranslationActivation",
            $"Translation activation transition failed: {exception}"));
    this.RegisterStructuredTooltipLifecycleHandlers();
    this.startupAudit.Mark(PluginStartupStage.RuntimeServicesBuilt);

    this.atkTextNodeBufferWrapper = new AtkTextNodeBufferWrapper();



    FrameworkInterface.Update += this.Tick;
    this.startupAudit.Mark(PluginStartupStage.FrameworkUpdateRegistered);

    this.questToastRuntime = this.CreateQuestToastRuntime();
    this.RegisterQuestToastRuntime();
    this.toastGuiSupportedToastRuntime = this.CreateToastGuiSupportedToastRuntime();
    this.RegisterToastGuiSupportedToastRuntime();
    this.toastGuiCaptureRuntime = this.CreateToastGuiCaptureRuntime();
    this.RegisterToastGuiCaptureRuntime();
    this.namePlateTranslationRuntime = this.CreateNamePlateTranslationRuntime();
    this.RegisterNamePlateTranslationRuntime();

    this.EgloAddonHandler();
    this.startupAudit.Mark(PluginStartupStage.AddonHandlersRegistered);

    this.RegisterOverlays();
    this.startupAudit.Mark(PluginStartupStage.OverlaysRegistered);

    this.dbEditorWindow = new DbEditorWindow(this.dbEditorModel, this.persistenceCoordinator!);
    this.translatorMetricsWindow = new TranslatorMetricsWindow(
        this.configuration,
        this.OpenDbEditorForTable,
        this.RetranslateVisibleDialogueAndPersistAsync);
    // Subscribe to draw it:
    PluginInterface.UiBuilder.Draw += this.DrawDbEditorWindow;
    PluginInterface.UiBuilder.Draw += this.DrawTranslatorMetricsWindow;

    PluginInterface.UiBuilder.Draw += this.BuildUi;
    this.startupAudit.Mark(PluginStartupStage.PluginUiRegistered);
    this.structuredDialogueGlossaryRuntimeSignature =
        this.ComputeStructuredDialogueGlossaryRuntimeSignature();
    this.namePlatePresentationSignature =
        this.ComputeNamePlatePresentationSignature();
    this.translationRuntimeSignature =
        this.ComputeTranslationRuntimeSignature();
    this.addonHandlerRegistrationSignature =
        this.ComputeAddonHandlerRegistrationSignature();
    this.runtimeConfigurationReady = true;
    this.RefreshNativeFontProfile();
    this.startupAudit.Mark(PluginStartupStage.StartupComplete);
    this.TryShowTranslationActivationBlockedNotification();
  }

  /// <summary>Applies pending migrations and loads startup database projections before registering callbacks.</summary>
  /// <param name="contextFactory">The factory shared with the runtime persistence coordinator.</param>
  /// <param name="cancellationToken">Cancels startup.</param>
  /// <returns>A task completed when required startup projections are loaded.</returns>
  private async Task PrepareDatabaseAsync(
      EchoglossianDbContextRuntimeFactory contextFactory,
      CancellationToken cancellationToken)
  {
    // Preserve the startup connection settings for migration, independently
    // of the runtime coordinator's short request timeout.
    await using (var context = new EchoglossianDbContext(ConfigDirectory))
    {
      await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
      this.dbEditorModel = context.Model;
      await ActionTooltipCacheManager.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
      await TraitCacheManager.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
      await ReferenceTextCacheRegistry.PreloadAllAsync(context, cancellationToken).ConfigureAwait(false);
      await ItemTooltipCacheManager.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
      await TooltipTextCacheManager.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
    }

    cancellationToken.ThrowIfCancellationRequested();
    this.persistenceCoordinator = new PersistenceCoordinator(
        contextFactory,
        warningLog: PluginRuntimeLog.Warning,
        errorLog: PluginRuntimeLog.Error);
    this.capabilityPersistenceWriter = new LlmCapabilityPersistenceWriter(this.persistenceCoordinator);
    this.referenceTextPersistenceWriter = new ReferenceTextPersistenceWriter(this.persistenceCoordinator);
    this.actionItemTooltipPersistenceWriter = new ActionItemTooltipPersistenceWriter(this.persistenceCoordinator);
    this.dialoguePersistenceWriter = new DialoguePersistenceWriter(this.persistenceCoordinator);
    this.uiSurfacePersistenceWriter = new UiSurfacePersistenceWriter(this.persistenceCoordinator);
    this.gameWindowPersistenceWriter = new GameWindowPersistenceWriter(this.persistenceCoordinator);
    this.stringArrayDataPersistenceWriter = new StringArrayDataPersistenceWriter(this.persistenceCoordinator);
    this.translationFailurePersistenceWriter = new TranslationFailurePersistenceWriter(this.persistenceCoordinator);
    TranslationFailurePersistenceRuntime.Register(this.translationFailurePersistenceWriter);
    this.questPlatePersistenceWriter = new QuestPlatePersistenceWriter(
        this.persistenceCoordinator,
        this.questPlateRuntimeCache);
    LlmCapabilityPersistenceRuntime.Register(this.capabilityPersistenceWriter);
    this.startupAudit.Mark(PluginStartupStage.PersistenceCoordinatorStarted);
    DbFirstGameWindowAddonHandler.ClearSessionCaches();
    this.gameWindowPreloadTask = this.gameWindowPersistenceWriter?.PreloadAsync();
    this.stringArrayDataPreloadTask = this.stringArrayDataPersistenceWriter?.PreloadAsync();
    this.uiSurfacePreloadTask = this.uiSurfacePersistenceWriter?.PreloadAsync();
    this.translationFailurePreloadTask = this.translationFailurePersistenceWriter?.PreloadAsync();
    this.capabilityPreloadTask = this.capabilityPersistenceWriter?.PreloadAsync();
    this.startupAudit.Mark(PluginStartupStage.RuntimeCachesPreloaded);
  }

  [PluginService] public static IDataManager DManager { get; set; }

  [PluginService]
  public static IDalamudPluginInterface PluginInterface { get; set; } = null!;

  [PluginService]
  public static ICommandManager CommandManager { get; set; } = null!;

  [PluginService]
  public static IFramework FrameworkInterface { get; set; } = null!;

  [PluginService] public static IGameGui GameGuiInterface { get; set; } = null!;

  [PluginService] public static INamePlateGui NamePlateGuiInterface { get; set; } = null!;

  [PluginService] public static IObjectTable ObjectTableInterface { get; set; } = null!;

  [PluginService] public static ITargetManager TargetManagerInterface { get; set; } = null!;

  [PluginService] public static IPlayerState PlayerStateInterface { get; set; } = null!;

  [PluginService]
  public static IChatGui ChatGuiInterface { get; set; } = null!;

  [PluginService]
  public static IClientState ClientStateInterface { get; set; } = null!;

  [PluginService]
  public static ISeStringEvaluator SeStringEvaluator { get; set; } = null!;

  [PluginService] public static IToastGui ToastGuiInterface { get; set; } = null!;

  [PluginService]
  public static IUnlockState UnlockStateInterface { get; set; } = null!;

  [PluginService]
  public static IAddonEventManager EventManager { get; set; } = null!;

  [PluginService]
  public static IAddonLifecycle AddonLifecycle { get; set; } = null!;

  [PluginService] public static IPluginLog PluginLog { get; set; } = null!;

  [PluginService]
  public static INotificationManager NotificationManager { get; set; } = null!;

  [PluginService]
  public static ITextureProvider TextureProvider { get; set; } = null!;

  [PluginService]
  public static IGameInteropProvider NativeFontInterop { get; set; } = null!;

  /// <summary>
  /// Gets the startup audit state used by local mock lifecycle assertions.
  /// </summary>
  internal PluginStartupAudit StartupAudit => this.startupAudit;

  public string Name => Resources.Name;

  public static string ScriptCharList { get; set; }

  public static string SpecialFontFilePath { get; set; }

  public static string FontFilePath { get; set; }

  public static string SymbolsFontFilePath { get; set; }

  public static string DummyFontFilePath { get; set; }

  public static string LangComboFontFilePath { get; set; }

  public static string ComplementaryFont3FilePath { get; set; }

  public static string ComplementaryFont4FilePath { get; set; }

  public static string ComplementaryFont5FilePath { get; set; }

  public static string ComplementaryFont6FilePath { get; set; }

  public static string ComplementaryFont7FilePath { get; set; }

  public static LanguageInfo SelectedLanguage { get; set; }

  public List<ToastMessage> ErrorToastsCache =>
      ToastMessageCacheManager.GetSnapshot("Error");

  public List<ToastMessage> QuestToastsCache { get; set; }

  public List<ToastMessage> OtherToastsCache =>
      ToastMessageCacheManager.GetSnapshot("NonError");

  /// <inheritdoc />
  public ValueTask DisposeAsync() => new(this.disposal.Value);

  /// <summary>Bounds the host wait while the old lifetime retains ownership of cleanup.</summary>
  /// <returns>A task completed when cleanup finishes or the host wait expires.</returns>
  private Task DisposeWithDeadlineAsync()
  {
    return PluginShutdownGate.WaitForCleanupAsync(
        Task.Run(this.DisposeCoreAsync),
        PersistenceCoordinatorOptions.Default.ShutdownTimeout + TimeSpan.FromSeconds(1),
        () => PluginRuntimeLog.Warning(
            "Shutdown",
            "Plugin unload wait expired. A new load will wait for the previous cleanup."),
        error => PluginRuntimeLog.Error("Shutdown", $"Deferred plugin cleanup failed: {error}"));
  }

  /// <summary>Stops admission, restores native state and awaits the shared drains.</summary>
  /// <returns>A task completed when teardown has finished.</returns>
  private async Task DisposeCoreAsync()
  {
    this.startupAudit.Mark(PluginStartupStage.DisposeStarted);
    if (!this.ownsPluginLifetime)
    {
      this.DisposePrefetchOwners();
      this.startupAudit.Mark(PluginStartupStage.DisposeComplete);
      return;
    }

    try
    {
      await this.ShutdownOwnedRuntimeAsync().ConfigureAwait(false);
    }
    finally
    {
      try
      {
        if (ReferenceEquals(activeInstance, this))
        {
          ClearStartupCaches();
          activeInstance = null;
        }

        this.startupAudit.Mark(PluginStartupStage.DisposeComplete);
        DiagnosticFileEmitter.Shutdown();
        PluginRuntimeFileLog.Shutdown();
      }
      finally
      {
        PluginShutdownGate.Exit();
      }
    }
  }

  /// <summary>Closes admission before restoring native state and retires the workers.</summary>
  /// <returns>A task completed after the owned runtime has finished shutting down.</returns>
  private async Task ShutdownOwnedRuntimeAsync()
  {
    Task retiredTranslationDrain;
    lock (this.brokerLifecycleGate)
    {
      Volatile.Write(ref this.brokerShutdownStarted, true);
      this.queuedTranslationBroker?.StopAccepting();
      retiredTranslationDrain = Task.WhenAll(this.retiredBrokerDrains);
    }

    this.persistenceCoordinator?.StopAccepting();
    this.startupAudit.Mark(PluginStartupStage.PersistenceAdmissionsStopped);
    var configurationDrain = this.configurationSaveCoordinator?.CompleteAsync() ?? Task.CompletedTask;

    Task? persistenceDrain = null;
    try
    {
      if (this.capabilityPersistenceWriter is not null)
      {
        LlmCapabilityPersistenceRuntime.Unregister(this.capabilityPersistenceWriter);
      }

      this.referenceTextPersistenceWriter?.DisablePublication();
      this.actionItemTooltipPersistenceWriter?.DisablePublication();
      this.dialoguePersistenceWriter?.DisablePublication();
      this.uiSurfacePersistenceWriter?.DisablePublication();
      this.gameWindowPersistenceWriter?.DisablePublication();
      this.stringArrayDataPersistenceWriter?.DisablePublication();
      if (this.translationFailurePersistenceWriter is not null)
      {
        TranslationFailurePersistenceRuntime.Unregister(this.translationFailurePersistenceWriter);
      }

      this.questPlatePersistenceWriter?.DisablePublication();
      persistenceDrain = this.persistenceCoordinator?.DisposeAsync().AsTask();
      LiveModelRefreshCoordinator.ResetForPluginShutdown();

      if (this.frameworkSetupStarted)
      {
        await this.dispatchFramework(this.DisposeFrameworkResources, CancellationToken.None)
            .ConfigureAwait(false);
      }
      else
      {
        this.DisposeTextures();
        this.DisposePrefetchOwners();
      }
    }
    finally
    {
      persistenceDrain ??= this.persistenceCoordinator?.DisposeAsync().AsTask() ?? Task.CompletedTask;
      var translationDrain = this.queuedTranslationBroker?.DisposeAsync().AsTask() ?? Task.CompletedTask;
      await Task.WhenAll(
          persistenceDrain,
          this.PackageManager?.DisposeAsync().AsTask() ?? Task.CompletedTask,
          configurationDrain,
          translationDrain,
          retiredTranslationDrain,
          this.DrainNativeFontPreparationAsync(),
          this.gameWindowPreloadTask ?? Task.CompletedTask,
          this.stringArrayDataPreloadTask ?? Task.CompletedTask,
          this.uiSurfacePreloadTask ?? Task.CompletedTask,
          this.translationFailurePreloadTask ?? Task.CompletedTask,
          this.capabilityPreloadTask ?? Task.CompletedTask).ConfigureAwait(false);
    }
  }

  /// <summary>Restores native UI and removes game-thread registrations before draining persistence.</summary>
  private void DisposeFrameworkResources()
  {
    this.runtimeConfigurationReady = false;
    this.StopNativeFontSession();
    FrameworkInterface.Update -= this.Tick;
    this.startupAudit.Mark(PluginStartupStage.FrameworkUpdateUnregistered);
    PluginInterface.UiBuilder.OpenMainUi -= this.ConfigWindow;
    PluginInterface.UiBuilder.OpenConfigUi -= this.ConfigWindow;
    PluginInterface.UiBuilder.Draw -= this.BuildUi;
    PluginInterface.UiBuilder.Draw -= this.DrawDbEditorWindow;
    PluginInterface.UiBuilder.Draw -= this.DrawTranslatorMetricsWindow;
    this.dbEditorWindow?.Dispose();
    this.dbEditorWindow = null;
    this.startupAudit.Mark(PluginStartupStage.PluginUiUnregistered);

    // The framework may have stopped ticking during game shutdown.
    if (!FrameworkInterface.IsFrameworkUnloading)
    {
      if (this.registeredAddonHandlers is not null)
      {
        RestoreMutatedAddonHandlers(this.registeredAddonHandlers);
      }

      this.ResetStructuredTooltipUiRuntime();
    }

    this.UnregisterStructuredTooltipLifecycleHandlers();

    AddonLifecycle.UnLogAddon("CutSceneSelectString");
    this.hoverTooltipManager?.Clear();
    this.rtlTexturePresentationService?.Clear();
    if (this.registeredAddonHandlers != null)
    {
      AddonHandlerRegistrar.UnregisterMany(
          this.registeredAddonHandlers,
          AddonLifecycle);
    }

    this.ClearAcceptedQuestPrefetchState();
    this.DisposePrefetchOwners();
    this.ClearTraitDetailPrefetchState();
    this.ClearReferenceTextPrefetchState();
    this.ClearNamePlatePrefetchState();
#if DEBUG
    this.StopAllAddonProbeWatches();
#endif

    if (this.questToastRuntime is not null)
    {
      this.UnregisterQuestToastRuntime();
    }

    if (this.toastGuiSupportedToastRuntime is not null)
    {
      this.UnregisterToastGuiSupportedToastRuntime();
    }

    if (this.toastGuiCaptureRuntime is not null)
    {
      this.UnregisterToastGuiCaptureRuntime();
    }

    if (this.namePlateTranslationRuntime is not null)
    {
      this.UnregisterNamePlateTranslationRuntime();
      this.namePlateTranslationRuntime.Dispose();
    }

    this.queuedTranslationBroker?.Dispose();
    this.translationOverlayRenderer?.Dispose();
    this.uiFontRuntime?.Dispose();
    this.rtlTexturePresentationService?.Dispose();
    this.startupAudit.Mark(PluginStartupStage.RuntimeServicesDisposed);
    this.DisposeTextures();

    this.talkOverlay.Dispose();
    this.battleTalkOverlay.Dispose();
    this.talkSubtitleOverlay.Dispose();
    this.toastOverlay.Dispose();
    this.errorToastOverlay.Dispose();
    this.namePlateOverlay.Dispose();
    this.chatBubbleOverlay.Dispose();
    this.cutSceneSelectStringOverlay.Dispose();
    this.actionDetailOverlay.Dispose();
    this.itemDetailOverlay.Dispose();
    this.DisposeMiniTalkBubbleOverlays();

    this.GlyphRangeConfigText?.Free();
    this.GlyphRangeMainText = null;
    this.GlyphRangeConfigText = null;

    CommandManager.RemoveHandler(SlashCommand);
    CommandManager.RemoveHandler(DBManagerWindowCommand);
    CommandManager.RemoveHandler(TranslatorDebuggerWindowCommand);
#if DEBUG
    CommandManager.RemoveHandler(AddonProbeCommand);
    CommandManager.RemoveHandler(QuestProbeCommand);
    CommandManager.RemoveHandler(TooltipRegisterLoggingCommand);
#endif
  }

  /// <summary>Disposes prefetch resources created before framework registration.</summary>
  private void DisposePrefetchOwners()
  {
    this.acceptedQuestPrefetchActionPump.Dispose();
    this.acceptedQuestDialogueMetadataOperations.Dispose();
    this.acceptedQuestDialogueMetadataGenerationCancellationSource.Dispose();
  }

  /// <summary>Releases embedded textures acquired by a full or partial load.</summary>
  private void DisposeTextures()
  {
    this.pixImage?.Dispose();
    this.cryptoImage?.Dispose();
    this.choiceImage?.Dispose();
    this.cutsceneChoiceImage?.Dispose();
    this.talkImage?.Dispose();
    this.logo?.Dispose();
  }

  /// <summary>Clears runtime caches after their producers and callbacks have stopped.</summary>
  private static void ClearStartupCaches()
  {
    QuestUiTranslationCache.Clear();
    QuestHoverTranslationCache.Clear();
    StringArrayDataCacheManager.Clear();
    GameWindowCacheManager.Clear();
    ToastMessageCacheManager.Clear();
    ContextMenuTextCacheManager.Clear();
    NamePlateCacheManager.Clear();
    TranslationFailureCacheManager.Clear();
    LlmCapabilityCacheManager.Clear();
    ActionTooltipCacheManager.Clear();
    TraitCacheManager.Clear();
    ReferenceTextCacheRegistry.ClearAll();
    ItemTooltipCacheManager.Clear();
    TooltipTextCacheManager.Clear();
    DbFirstGameWindowAddonHandler.ClearSessionCaches();
    QuestLuminaResolver.Clear();
    QuestProgressResolver.Clear();
    QuestTodoProgressResolver.Clear();
  }

}


