// <copyright file="CharacterStatusCompatibilityTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Generic;

using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;

using Echoglossian.Mock.Scenarios;
using Echoglossian.NativeUI.AddonHandlers.Character;
using Echoglossian.NativeUI.Helpers;

using Xunit;

namespace Echoglossian.Mock.Tests;

/// <summary>Exercises ownership before any CharacterStatus native callback.</summary>
public sealed class CharacterStatusCompatibilityTests
{
    /// <summary>Checks both a fresh panel and attachment to an open panel.</summary>
    /// <param name="first">First observed event for the modified panel.</param>
    [Theory]
    [InlineData(AddonEvent.PreSetup)]
    [InlineData(AddonEvent.PreDraw)]
    public void RefinedPanel_SkipsCallbacksUntilNextSetup(AddonEvent first)
    {
        var config = new Config { TranslateCharacterWindow = true };
        var handler = new StatusProbe(config) { Loaded = true };
        var lifecycle = new ScenarioAddonLifecycle();
        AddonHandlerRegistrar.Register("CharacterStatus", handler, lifecycle);

        Assert.Equal(1, lifecycle.Raise(first, "CharacterStatus"));
        handler.Loaded = false;
        for (var i = 0; i < 1000; i++)
        {
            Assert.Equal(1, lifecycle.Raise(AddonEvent.PreDraw, "CharacterStatus"));
        }

        foreach (var evt in new[]
                 {
                     AddonEvent.PreRefresh, AddonEvent.PreRequestedUpdate,
                     AddonEvent.PreHide, AddonEvent.PreFinalize,
                 })
        {
            Assert.Equal(1, lifecycle.Raise(evt, "CharacterStatus"));
        }

        Assert.Empty(handler.Events);
        Assert.Equal(1, handler.Scans);
        Assert.True(config.TranslateCharacterWindow);

        lifecycle.Raise(AddonEvent.PreSetup, "CharacterStatus");
        lifecycle.Raise(AddonEvent.PreDraw, "CharacterStatus");
        Assert.Equal(new[] { AddonEvent.PreSetup, AddonEvent.PreDraw }, handler.Events);
        Assert.Equal(2, handler.Scans);

        handler.Loaded = true;
        lifecycle.Raise(AddonEvent.PreSetup, "CharacterStatus");
        lifecycle.Raise(AddonEvent.PreDraw, "CharacterStatus");
        Assert.Equal(2, handler.Events.Count);
        Assert.Equal(3, handler.Scans);
        handler.OnPluginUnload();
    }

    /// <summary>Records dispatch in place of native reads and writes.</summary>
    private sealed class StatusProbe(Config config)
        : CharacterStatusSubWindowHandler(
            config,
            new HoverTooltipManager(config, null!, null!, _ => null),
            null!)
    {
        public bool Loaded { get; set; }

        public int Scans { get; private set; }

        public List<AddonEvent> Events { get; } = [];

        /// <inheritdoc />
        internal override IEnumerable<(string InternalName, bool IsLoaded)> GetInstalledPlugins()
        {
            this.Scans++;
            return [("CharacterPanelRefinedExtra", true), ("CharacterPanelRefined", this.Loaded)];
        }

        /// <inheritdoc />
        protected override void OnLifecycleEvent(AddonEvent evt, AddonArgs args)
        {
            this.Events.Add(evt);
        }

        /// <inheritdoc />
        protected override void OnPreDrawEvent(AddonEvent evt, AddonArgs args)
        {
            this.Events.Add(evt);
        }

        /// <inheritdoc />
        protected override void OnCleanupEvent(AddonEvent evt, AddonArgs args)
        {
            this.Events.Add(evt);
        }
    }
}
