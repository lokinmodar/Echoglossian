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

    /// <summary>Checks that one texture slot can hold four masks at the same coordinates.</summary>
    [Fact]
    public async Task UploadAsync_PackedChannels_KeepMasksInGameChannelOrder()
    {
        var textures = DispatchProxy.Create<ITextureProvider, DeferredTextureProvider>();
        var provider = (DeferredTextureProvider)(object)textures;
        provider.FirstWrap = new TrackingTextureWrap();
        using var atlas = new NativeFontAtlas(64, 64, packedChannels: true);
        var font = new NativeFontMetrics(62, 64, 64, 62, 62, 9);
        const int size = 62;
        byte[] coverages = [33, 77, 121, 165];
        for (var channel = 0; channel < coverages.Length; channel++)
        {
            var alpha = new byte[size * size];
            Array.Fill(alpha, coverages[channel]);
            var mask = new NativeFontRasterizer.Glyph(0, -size, size, size, size, alpha);
            var glyph = atlas.Add((uint)('A' + channel), font, mask);
            Assert.Equal((1, 1, channel, 9), glyph.Packed);
        }

        Assert.Throws<InvalidDataException>(() => atlas.Add(
            'E', font, new NativeFontRasterizer.Glyph(0, -size, size, size, size, new byte[size * size])));
        await atlas.UploadAsync(textures, CancellationToken.None);

        Assert.Equal(1, provider.UploadCount);
        const int pixelOffset = (64 + 1) * 4;
        Assert.Equal(new byte[] { 121, 77, 33, 165 }, provider.LastPixels.Slice(pixelOffset, 4).ToArray());
    }

    /// <summary>Checks that matching variants reuse atlas coordinates and own independent native glyph arrays.</summary>
    [Fact]
    public async Task BuildAsync_MatchingVariantsReuseTheSameAtlasGlyphs()
    {
        var textures = DispatchProxy.Create<ITextureProvider, DeferredTextureProvider>();
        var provider = (DeferredTextureProvider)(object)textures;
        provider.FirstWrap = new TrackingTextureWrap();
        var baseline = CreateRequest(FontType.Axis);
        var original = Assert.Single(baseline.Variants);
        var same = original with { Index = 1, Characters = [new Rune('A')] };
        var different = original with { Index = 2, Characters = [new Rune('B')] };
        var request = baseline with { Variants = [original, same, different] };

        using var result = Assert.Single(await NativeFontPreparation.BuildAsync(
            [request], textures, request.Selection.FilePath!, CancellationToken.None));

        Assert.Null(result.Error);
        Assert.Equal(3, result.Faces.Count);
        unsafe
        {
            var first = result.Faces[0].Face;
            var second = result.Faces[1].Face;
            var third = result.Faces[2].Face;
            var firstA = first.FindGlyph('A');
            var secondA = second.FindGlyph('A');
            Assert.True(firstA != null && secondA != null);
            Assert.True(firstA != secondA);
            Assert.Equal(firstA->Packed, secondA->Packed);
            Assert.True(third.FindGlyph('A') == null);
            Assert.True(third.FindGlyph('B') != null);
            first.Dispose();
            Assert.Equal((uint)'A', second.FindGlyph('A')->Utf8Value);
        }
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

        public ReadOnlyMemory<byte> LastPixels { get; private set; }

        public IDalamudTextureWrap? FirstWrap { get; set; }

        public TaskCompletionSource<IDalamudTextureWrap> LastUpload { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Assert.Equal(nameof(ITextureProvider.CreateFromRawAsync), targetMethod?.Name);
            Assert.NotNull(args);
            this.LastPixels = Assert.IsType<ReadOnlyMemory<byte>>(args[1]);
            Assert.Equal(64 * 64 * 4, this.LastPixels.Length);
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
