// <copyright file="TranslationActivationCoordinatorTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.Tests;

using Xunit;

/// <summary>
/// Covers global translation activation sequencing and transition gating.
/// </summary>
public sealed class TranslationActivationCoordinatorTests
{
    /// <summary>
    /// Verifies that disabling persists the source of truth before runtime cleanup.
    /// </summary>
    [Fact]
    public async Task Disable_PersistsBeforeRuntimeCleanup()
    {
        var config = new Config { Translate = true };
        var events = new List<string>();
        var coordinator = CreateCoordinator(
            config,
            persist: saved => events.Add($"persist:{saved.Translate}"),
            disable: () => events.Add("disable"));

        var outcome = await coordinator.RequestAsync(
            TranslationActivationRequest.Disable);

        Assert.Equal(TranslationActivationResult.Disabled, outcome.Status);
        Assert.False(config.Translate);
        Assert.Equal(
            new[] { "persist:False", "disable" },
            events);
        Assert.Equal(TranslationActivationState.Disabled, coordinator.State);
    }

    /// <summary>
    /// Verifies that enabling validates first, then persists before runtime reactivation.
    /// </summary>
    [Fact]
    public async Task Enable_ValidatesThenPersistsBeforeRuntimeReactivation()
    {
        var config = new Config { Translate = false };
        var events = new List<string>();
        var coordinator = CreateCoordinator(
            config,
            getBlockReason: () =>
            {
                events.Add("validate");
                return TranslationActivationGuard.BlockReason.None;
            },
            persist: saved => events.Add($"persist:{saved.Translate}"),
            enable: () => events.Add("enable"));

        var outcome = await coordinator.RequestAsync(
            TranslationActivationRequest.Enable);

        Assert.Equal(TranslationActivationResult.Enabled, outcome.Status);
        Assert.True(config.Translate);
        Assert.Equal(
            new[] { "validate", "persist:True", "enable" },
            events);
        Assert.Equal(TranslationActivationState.Enabled, coordinator.State);
    }

    /// <summary>
    /// Verifies that an invalid engine configuration leaves persisted state off.
    /// </summary>
    [Fact]
    public async Task Enable_WhenBlocked_DoesNotPersistOrReactivate()
    {
        var config = new Config { Translate = false };
        var persisted = false;
        var enabled = false;
        var coordinator = CreateCoordinator(
            config,
            getBlockReason: () =>
                TranslationActivationGuard.BlockReason.EngineConfigurationIncomplete,
            persist: _ => persisted = true,
            enable: () => enabled = true);

        var outcome = await coordinator.RequestAsync(
            TranslationActivationRequest.Enable);

        Assert.Equal(TranslationActivationResult.Blocked, outcome.Status);
        Assert.Equal(
            TranslationActivationGuard.BlockReason.EngineConfigurationIncomplete,
            outcome.BlockReason);
        Assert.False(config.Translate);
        Assert.False(persisted);
        Assert.False(enabled);
    }

    /// <summary>
    /// Verifies that a second request is rejected while Framework-thread work is pending.
    /// </summary>
    [Fact]
    public async Task RequestAsync_WhileTransitioning_BlocksReentry()
    {
        var config = new Config { Translate = false };
        var scheduled = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = CreateCoordinator(
            config,
            runOnFrameworkThread: async action =>
            {
                scheduled.SetResult(true);
                await release.Task;
                action();
            });

        var firstRequest = coordinator.RequestAsync(
            TranslationActivationRequest.Enable);
        await scheduled.Task;

        Assert.Equal(
            TranslationActivationState.Transitioning,
            coordinator.State);
        var secondOutcome = await coordinator.RequestAsync(
            TranslationActivationRequest.Toggle);
        Assert.Equal(
            TranslationActivationResult.TransitionInProgress,
            secondOutcome.Status);

        release.SetResult(true);
        var firstOutcome = await firstRequest;
        Assert.Equal(TranslationActivationResult.Enabled, firstOutcome.Status);
    }

    /// <summary>
    /// Verifies that automatic constraint enforcement remains visible through
    /// the coordinator state when it changes the persistent source of truth.
    /// </summary>
    [Fact]
    public void State_WhenConfigurationChangesExternally_ReflectsSourceOfTruth()
    {
        var config = new Config { Translate = true };
        var coordinator = CreateCoordinator(config);

        config.Translate = false;

        Assert.Equal(TranslationActivationState.Disabled, coordinator.State);
    }

    /// <summary>
    /// Verifies a failed enable transition rolls persisted state back to off.
    /// </summary>
    [Fact]
    public async Task Enable_WhenRuntimeFails_RollsBackToDisabled()
    {
        var config = new Config { Translate = false };
        var persistedStates = new List<bool>();
        var disableCount = 0;
        var coordinator = CreateCoordinator(
            config,
            persist: saved => persistedStates.Add(saved.Translate),
            disable: () => disableCount++,
            enable: () => throw new InvalidOperationException("test"));

        var outcome = await coordinator.RequestAsync(
            TranslationActivationRequest.Enable);

        Assert.Equal(TranslationActivationResult.Failed, outcome.Status);
        Assert.False(config.Translate);
        Assert.Equal(new[] { true, false }, persistedStates);
        Assert.Equal(1, disableCount);
        Assert.Equal(TranslationActivationState.Disabled, coordinator.State);
    }

    /// <summary>
    /// Verifies toggle requests invert the persisted global state.
    /// </summary>
    /// <param name="initialState">The state before the request.</param>
    /// <param name="expectedState">The state after the request.</param>
    /// <param name="expectedResult">The expected transition result.</param>
    [Theory]
    [InlineData(
        false,
        true,
        "Enabled")]
    [InlineData(
        true,
        false,
        "Disabled")]
    public async Task Toggle_InvertsCurrentState(
        bool initialState,
        bool expectedState,
        string expectedResult)
    {
        var config = new Config { Translate = initialState };
        var coordinator = CreateCoordinator(config);

        var outcome = await coordinator.RequestAsync(
            TranslationActivationRequest.Toggle);

        Assert.Equal(
            Enum.Parse<TranslationActivationResult>(expectedResult),
            outcome.Status);
        Assert.Equal(expectedState, config.Translate);
    }

    /// <summary>
    /// Checks that the preset saves once and refreshes the appropriate runtime.
    /// </summary>
    /// <param name="alreadyEnabled">Whether translation was active before applying the preset.</param>
    /// <returns>A task that completes after both activation requests.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnableRecommended_AppliesBeforeSavingAndRefreshesOnce(bool alreadyEnabled)
    {
        var config = new Config
        {
            Lang = 2,
            Translate = alreadyEnabled,
            TalkTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslation,
        };
        var events = new List<string>();
        var coordinator = CreateCoordinator(
            config,
            persist: saved =>
            {
                Assert.True(saved.Translate);
                Assert.True(saved.TranslateTalk);
                Assert.Equal(JournalTranslationDisplayMode.TooltipTranslation, saved.TalkTranslationDisplayMode);
                events.Add("persist");
            },
            enable: () => events.Add("enable"),
            refresh: () => events.Add("refresh"));

        var first = await coordinator.RequestAsync(TranslationActivationRequest.EnableRecommended);
        var repeated = await coordinator.RequestAsync(TranslationActivationRequest.EnableRecommended);

        Assert.Equal(TranslationActivationResult.Enabled, first.Status);
        Assert.Equal(TranslationActivationResult.AlreadyEnabled, repeated.Status);
        Assert.Equal(new[] { "persist", alreadyEnabled ? "refresh" : "enable" }, events);
    }

    /// <summary>Checks that missing prerequisites leave a customized setup untouched.</summary>
    /// <returns>A task that completes when the blocked request returns.</returns>
    [Fact]
    public async Task EnableRecommended_WhenBlocked_LeavesSurfaceSettingsUntouched()
    {
        var config = new Config
        {
            Lang = 2,
            TranslateTalk = false,
            TalkTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips,
        };
        var coordinator = CreateCoordinator(
            config,
            getBlockReason: () => TranslationActivationGuard.BlockReason.MissingRequiredAssets);

        var outcome = await coordinator.RequestAsync(TranslationActivationRequest.EnableRecommended);

        Assert.Equal(TranslationActivationResult.Blocked, outcome.Status);
        Assert.Equal(TranslationActivationGuard.BlockReason.MissingRequiredAssets, outcome.BlockReason);
        Assert.False(config.Translate);
        Assert.False(config.TranslateTalk);
        Assert.Equal(
            JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips,
            config.TalkTranslationDisplayMode);
    }

    /// <summary>
    /// Creates a coordinator with direct defaults for sequencing tests.
    /// </summary>
    /// <param name="config">The configuration under test.</param>
    /// <param name="getBlockReason">Optional activation guard delegate.</param>
    /// <param name="persist">Optional persistence delegate.</param>
    /// <param name="runOnFrameworkThread">Optional Framework dispatcher.</param>
    /// <param name="disable">Optional runtime disable delegate.</param>
    /// <param name="enable">Optional runtime enable delegate.</param>
    /// <param name="refresh">Optional live presentation refresh delegate.</param>
    /// <returns>The configured coordinator.</returns>
    private static TranslationActivationCoordinator CreateCoordinator(
        Config config,
        Func<TranslationActivationGuard.BlockReason>? getBlockReason = null,
        Action<Config>? persist = null,
        Func<Action, Task>? runOnFrameworkThread = null,
        Action? disable = null,
        Action? enable = null,
        Action? refresh = null)
    {
        return new TranslationActivationCoordinator(
            config,
            getBlockReason ??
            (() => TranslationActivationGuard.BlockReason.None),
            persist ?? (_ => { }),
            runOnFrameworkThread ??
            (action =>
            {
                action();
                return Task.CompletedTask;
            }),
            disable ?? (() => { }),
            enable ?? (() => { }),
            refresh ?? (() => { }),
            _ => { });
    }
}
