// <copyright file="NativeFontPreparationTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Reflection;
using System.Text;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

using Echoglossian.NativeUI.Helpers;

using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises asynchronous font preparation without access to game memory or a GPU.</summary>
public sealed class NativeFontPreparationTests
{
    /// <summary>Checks that the result waits for the upload and is still detached from game fonts.</summary>
    [Fact]
    public async Task BuildAsync_WaitsForUploadBeforeReturningDetachedFaces()
    {
        var textures = DispatchProxy.Create<ITextureProvider, DeferredTextureProvider>();
        var provider = (DeferredTextureProvider)(object)textures;
        var request = CreateRequest(FontType.Axis);
        var task = NativeFontPreparation.BuildAsync([request], textures, request.Selection.FilePath!, CancellationToken.None);
        var wrap = new TrackingTextureWrap();

        Assert.False(task.IsCompleted);
        Assert.Equal(1, provider.UploadCount);
        provider.LastUpload.SetResult(wrap);

        using var result = Assert.Single(await task);
        Assert.Null(result.Error);
        Assert.Equal(1, result.PageCount);
        var face = Assert.Single(result.Faces).Face;
        Assert.Equal(1, face.GlyphCount);
        unsafe
        {
            Assert.True(face.Original == null);
            Assert.True(face.Copy == null);
        }

        Assert.Equal(0, wrap.Disposals);
    }

    /// <summary>Checks that cancellation disposes completed and late-arriving texture wraps.</summary>
    [Fact]
    public async Task BuildAsync_CancelDuringUpload_ReleasesEveryOwnedWrap()
    {
        var textures = DispatchProxy.Create<ITextureProvider, DeferredTextureProvider>();
        var provider = (DeferredTextureProvider)(object)textures;
        var first = new TrackingTextureWrap();
        var second = new TrackingTextureWrap();
        provider.FirstWrap = first;
        using var cancellation = new CancellationTokenSource();
        var axis = CreateRequest(FontType.Axis);
        var jupiter = CreateRequest(FontType.Jupiter);

        var task = NativeFontPreparation.BuildAsync([axis, jupiter], textures, axis.Selection.FilePath!, cancellation.Token);
        Assert.False(task.IsCompleted);
        Assert.Equal(2, provider.UploadCount);

        cancellation.Cancel();
        provider.LastUpload.SetResult(second);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(1, first.Disposals);
        Assert.Equal(1, second.Disposals);
    }

    /// <summary>Creates a small captured variant with one ordinary glyph.</summary>
    /// <param name="family">The native family to prepare.</param>
    /// <returns>A request using the bundled Noto font.</returns>
    private static NativeFontPreparation.Request CreateRequest(FontType family)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSans-Medium.ttf");
        return new(
            new NativeFontSelection(80, family, null, path),
            [new(0, "test.fdt", new(12, 64, 64, 12, 14, 7), [new Rune('A')])]);
    }

    /// <summary>Provides an asynchronous texture upload that the test controls.</summary>
    public class DeferredTextureProvider : DispatchProxy
    {
        public int UploadCount { get; private set; }

        public IDalamudTextureWrap? FirstWrap { get; set; }

        public TaskCompletionSource<IDalamudTextureWrap> LastUpload { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Assert.Equal(nameof(ITextureProvider.CreateFromRawAsync), targetMethod?.Name);
            Assert.NotNull(args);
            Assert.Equal(64 * 64 * 4, Assert.IsType<ReadOnlyMemory<byte>>(args[1]).Length);
            this.UploadCount++;
            return this.UploadCount == 1 && this.FirstWrap != null
                ? Task.FromResult(this.FirstWrap)
                : this.LastUpload.Task;
        }
    }

    /// <summary>Records how often the texture is released.</summary>
    private sealed class TrackingTextureWrap : IDalamudTextureWrap
    {
        public int Disposals { get; private set; }

        public ImTextureID Handle => default;

        public int Width => 64;

        public int Height => 64;

        /// <inheritdoc />
        public void Dispose()
        {
            this.Disposals++;
        }
    }
}
