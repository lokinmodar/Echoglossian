// <copyright file="MapSurfaceStringArrayHandlerContractTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.IO;

using Echoglossian.NativeUI.AddonHandlers.Quest;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Verifies the cache-only native map consumer boundary.
/// </summary>
public sealed class MapSurfaceStringArrayHandlerContractTests
{
    /// <summary>
    ///     Ensures addon lifecycle callbacks consume only the immutable sheet
    ///     catalog and committed shared MapText cache.
    /// </summary>
    [Fact]
    public void MapSurface_UsesOnlyCatalogAndCommittedMapCache()
    {
        var source = ReadMapSurfaceHandlerSource();

        Assert.Contains("MapSheetCatalogRegistry.TryGet", source);
        Assert.Contains("ReferenceTextCacheRegistry.MapTexts.Revision", source);
        Assert.Contains("MapTextPresentationLookup.Build", source);
        Assert.DoesNotContain("StringArrayDataCacheManager", source);
        Assert.DoesNotContain("FindStringArrayData", source);
        Assert.DoesNotContain("PersistStringArrayData", source);
        Assert.DoesNotContain("TranslatePayloadAsync", source);
        Assert.DoesNotContain("QueueTranslation", source);
        Assert.DoesNotContain("GetExcelSheet", source);
        Assert.DoesNotContain("DManager", source);
    }

    /// <summary>
    ///     Ensures full map, MiniMap, Teleport, and TeleportTown resolve their
    ///     intended native identities while sharing the same catalog/cache
    ///     consumer.
    /// </summary>
    [Fact]
    public void MapSurface_UsesStableContextForEveryMapConsumer()
    {
        var source = ReadMapSurfaceHandlerSource();

        Assert.Contains("agentMap->SelectedMapId", source);
        Assert.Contains("agentMap->CurrentMapId", source);
        Assert.Contains("isAreaMap && selectedMapId != 0", source);
        Assert.Contains("ClientStateInterface.TerritoryType", source);
        Assert.Contains("AgentTelepotTown.Instance()", source);
        Assert.Contains("data->Entries", source);
        Assert.Contains("entry.PlaceNameId2", source);
        Assert.Contains("AgentTeleport.Instance()", source);
        Assert.Contains("agent->AetheryteList", source);
        Assert.Contains("catalog.GetAetheryteIdentities", source);
    }

    /// <summary>
    ///     Ensures browsing a remote full map does not change MiniMap or
    ///     TeleportTown context while AreaMap follows the selected map.
    /// </summary>
    [Fact]
    public void ResolveMapContextIds_SeparatesSelectedAndCurrentConsumers()
    {
        var areaMap = MapSurfaceStringArrayHandler.ResolveMapContextIds(
            "AreaMap",
            selectedMapId: 200,
            currentMapId: 100,
            clientMapId: 90,
            territoryId: 10);
        var miniMap = MapSurfaceStringArrayHandler.ResolveMapContextIds(
            MapSurfaceStringArrayHandler.MiniMapAddonName,
            selectedMapId: 200,
            currentMapId: 100,
            clientMapId: 90,
            territoryId: 10);
        var teleportTown = MapSurfaceStringArrayHandler.ResolveMapContextIds(
            MapSurfaceStringArrayHandler.TeleportTownAddonName,
            selectedMapId: 200,
            currentMapId: 100,
            clientMapId: 90,
            territoryId: 10);

        Assert.Equal((200U, 0U), areaMap);
        Assert.Equal((100U, 10U), miniMap);
        Assert.Equal((100U, 10U), teleportTown);
    }

    /// <summary>
    ///     Ensures both consumers fall back to ClientState.MapId only when the
    ///     corresponding AgentMap identity is unavailable.
    /// </summary>
    [Fact]
    public void ResolveMapContextIds_UsesClientMapFallback()
    {
        Assert.Equal(
            (90U, 0U),
            MapSurfaceStringArrayHandler.ResolveMapContextIds(
                "AreaMap",
                selectedMapId: 0,
                currentMapId: 0,
                clientMapId: 90,
                territoryId: 10));
        Assert.Equal(
            (90U, 10U),
            MapSurfaceStringArrayHandler.ResolveMapContextIds(
                "_NaviMap",
                selectedMapId: 200,
                currentMapId: 0,
                clientMapId: 90,
                territoryId: 10));
        Assert.Equal(
            (90U, 10U),
            MapSurfaceStringArrayHandler.ResolveMapContextIds(
                MapSurfaceStringArrayHandler.TeleportTownAddonName,
                selectedMapId: 200,
                currentMapId: 0,
                clientMapId: 90,
                territoryId: 10));
    }

    /// <summary>
    ///     Ensures AreaMap/MiniMap and the Aethernet Window can be enabled
    ///     independently while retaining the same map consumer implementation.
    /// </summary>
    [Fact]
    public void MapConsumers_UseIndependentConfigurationToggles()
    {
        var areaMapOnly = new Config
        {
            TranslateAreaMap = true,
        };
        var aethernetOnly = new Config
        {
            TranslateAethernetWindow = true,
        };
        var teleportOnly = new Config
        {
            TranslateTeleportWindow = true,
        };

        Assert.True(MapSurfaceStringArrayHandler.IsTranslationEnabled(
            MapSurfaceStringArrayHandler.AreaMapAddonName,
            areaMapOnly));
        Assert.True(MapSurfaceStringArrayHandler.IsTranslationEnabled(
            MapSurfaceStringArrayHandler.MiniMapAddonName,
            areaMapOnly));
        Assert.False(MapSurfaceStringArrayHandler.IsTranslationEnabled(
            MapSurfaceStringArrayHandler.TeleportTownAddonName,
            areaMapOnly));
        Assert.False(MapSurfaceStringArrayHandler.IsTranslationEnabled(
            MapSurfaceStringArrayHandler.AreaMapAddonName,
            aethernetOnly));
        Assert.True(MapSurfaceStringArrayHandler.IsTranslationEnabled(
            MapSurfaceStringArrayHandler.TeleportTownAddonName,
            aethernetOnly));
        Assert.False(MapSurfaceStringArrayHandler.IsTranslationEnabled(
            MapSurfaceStringArrayHandler.TeleportAddonName,
            aethernetOnly));
        Assert.True(MapSurfaceStringArrayHandler.IsTranslationEnabled(
            MapSurfaceStringArrayHandler.TeleportAddonName,
            teleportOnly));
        Assert.False(MapSurfaceStringArrayHandler.IsTranslationEnabled(
            MapSurfaceStringArrayHandler.TeleportTownAddonName,
            teleportOnly));
    }

    /// <summary>
    ///     Ensures the Aethernet Window consumes its own configured mode for
    ///     native, tooltip-only, and swap presentation.
    /// </summary>
    /// <param name="displayMode">The configured Aethernet Window mode.</param>
    [Theory]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslation)]
    [InlineData(JournalTranslationDisplayMode.TooltipTranslation)]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips)]
    public void AethernetWindow_UsesEveryConfiguredPresentationMode(
        JournalTranslationDisplayMode displayMode)
    {
        var config = new Config
        {
            AreaMapTranslationDisplayMode =
                JournalTranslationDisplayMode.NativeUiTranslation,
            AethernetWindowTranslationDisplayMode = displayMode,
        };

        Assert.Equal(
            displayMode,
            MapSurfaceStringArrayHandler.ResolveDisplayMode(
                MapSurfaceStringArrayHandler.TeleportTownAddonName,
                config));
    }

    /// <summary>
    ///     Ensures the Teleport Window consumes its own configured mode for
    ///     native, tooltip-only, and swap presentation.
    /// </summary>
    /// <param name="displayMode">The configured Teleport Window mode.</param>
    [Theory]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslation)]
    [InlineData(JournalTranslationDisplayMode.TooltipTranslation)]
    [InlineData(JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips)]
    public void TeleportWindow_UsesEveryConfiguredPresentationMode(
        JournalTranslationDisplayMode displayMode)
    {
        var config = new Config
        {
            AreaMapTranslationDisplayMode =
                JournalTranslationDisplayMode.NativeUiTranslation,
            TeleportWindowTranslationDisplayMode = displayMode,
        };

        Assert.Equal(
            displayMode,
            MapSurfaceStringArrayHandler.ResolveDisplayMode(
                MapSurfaceStringArrayHandler.TeleportAddonName,
                config));
    }

    /// <summary>
    ///     Ensures native mutation is gated by display mode while hover-only
    ///     presentation remains available without native writes.
    /// </summary>
    [Fact]
    public void MapSurface_OverlayOnlyPathDoesNotMutateNativeState()
    {
        var source = ReadMapSurfaceHandlerSource();

        Assert.Contains("if (!this.WritesNativeTranslation)", source);
        Assert.Contains("this.RestoreOwnedMutations();", source);
        Assert.Contains("if (this.UsesHoverTooltips)", source);
        Assert.Contains("textNode->NodeText.SetString", source);
    }

    /// <summary>
    ///     Ensures every restoration remains guarded by the exact value the
    ///     plugin previously applied.
    /// </summary>
    [Fact]
    public void MapSurface_RestoresOnlyExactOwnedMutations()
    {
        var source = ReadMapSurfaceHandlerSource();

        Assert.Contains("MapSurfaceArrayMutation", source);
        Assert.Contains("MapSurfaceTextNodeMutation", source);
        Assert.Contains("MapSurfaceAtkValueMutation", source);
        Assert.Contains("NativeMutationOwnership.TryRestore", source);
        Assert.Contains("mutation.AppliedText", source);
        Assert.Contains("mutation.OriginalText", source);
    }

    /// <summary>
    ///     Ensures the dense Teleport window applies sheet-backed names through
    ///     its lifecycle AtkValues and does not enter the global string-array
    ///     and native-node scan on every refresh or steady-state frame.
    /// </summary>
    [Fact]
    public void TeleportWindow_UsesAtkValueFastPathWithoutPerFrameTreeScan()
    {
        var source = ReadMapSurfaceHandlerSource();
        var eventStart = source.IndexOf(
            "private unsafe void OnMapSurfaceEvent",
            StringComparison.Ordinal);
        var fastPath = source.IndexOf(
            "this.ProcessTeleportAtkValueEvent(args);",
            eventStart,
            StringComparison.Ordinal);
        var genericScan = source.IndexOf(
            "this.ProcessMapSurface();",
            eventStart,
            StringComparison.Ordinal);

        Assert.True(fastPath >= 0 && fastPath < genericScan);
        Assert.Contains("AddonEvent.PreSetup", source);
        Assert.Contains("AddonSetupArgs setupArgs", source);
        Assert.Contains("AddonRefreshArgs refreshArgs", source);
        Assert.Contains("value.SetManagedString(appliedText)", source);
        Assert.Contains("if (!this.IsTeleportWindow)", source);
        Assert.Contains("if (!this.teleportPreDrawScanPending)", source);
    }

    /// <summary>
    ///     Ensures native-normalized output retains exact mutation ownership
    ///     before canonical lookup can reject the modified translation.
    /// </summary>
    [Fact]
    public void MapSurface_RetainsOwnedNativeOutputBeforeCanonicalLookup()
    {
        var source = ReadMapSurfaceHandlerSource();
        var arrayStart = source.IndexOf(
            "private unsafe void ProcessSubscribedStringArrays",
            StringComparison.Ordinal);
        var textNodeStart = source.IndexOf(
            "private unsafe int ProcessReadableTextNodes",
            StringComparison.Ordinal);
        var arrayRetain = source.IndexOf(
            "this.TryRetainExistingArrayMutation(",
            arrayStart,
            StringComparison.Ordinal);
        var arrayLookup = source.IndexOf(
            "lookup.TryResolve(currentText",
            arrayStart,
            StringComparison.Ordinal);
        var textNodeRetain = source.IndexOf(
            "this.TryRetainOrMoveTextNodeMutation(",
            textNodeStart,
            StringComparison.Ordinal);
        var textNodeLookup = source.IndexOf(
            "lookup.TryResolve(currentText",
            textNodeStart,
            StringComparison.Ordinal);

        Assert.True(arrayRetain >= 0 && arrayRetain < arrayLookup);
        Assert.True(textNodeRetain >= 0 && textNodeRetain < textNodeLookup);
        Assert.Contains("MapTextPresentationPair Pair", source);
    }

    /// <summary>
    ///     Ensures native text-node recreation can move existing ownership
    ///     without recapturing translated output as a canonical source.
    /// </summary>
    [Fact]
    public void MapSurface_MovesOwnedMutationAcrossRecreatedTextNode()
    {
        var source = ReadMapSurfaceHandlerSource();

        Assert.Contains("TryRetainOrMoveTextNodeMutation", source);
        Assert.Contains("TextNodeAddress = textNodeAddress", source);
        Assert.DoesNotContain("CaptureVisibleMapTextNodes", source);
    }

    /// <summary>
    ///     Ensures dense native scans are bounded and a map-cache revision
    ///     change invalidates the previous presentation lookup immediately.
    /// </summary>
    [Fact]
    public void MapSurface_BoundsPredrawAndTracksMapCacheRevision()
    {
        var source = ReadMapSurfaceHandlerSource();

        Assert.Contains("ShouldSkipStablePreDraw", source);
        Assert.Contains("StablePreDrawRescanInterval", source);
        Assert.Contains("ArmPreDrawRefreshWindow", source);
        Assert.Contains("cacheRevision", source);
        Assert.Contains("presentationLookupSignature", source);
    }

    /// <summary>
    ///     Reads the map handler source.
    /// </summary>
    /// <returns>The handler source text.</returns>
    private static string ReadMapSurfaceHandlerSource()
    {
        var root = FindRepositoryRoot();
        return File.ReadAllText(Path.Combine(
            root.FullName,
            "NativeUI",
            "AddonHandlers",
            "Quest",
            "MapSurfaceStringArrayHandler.cs"));
    }

    /// <summary>
    ///     Finds the repository root from the test output directory.
    /// </summary>
    /// <returns>The repository root directory.</returns>
    private static DirectoryInfo FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Echoglossian.slnx")))
            {
                return current;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate repository root.");
    }
}
