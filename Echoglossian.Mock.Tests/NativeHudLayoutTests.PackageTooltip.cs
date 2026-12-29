// <copyright file="NativeHudLayoutTests.PackageTooltip.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Echoglossian.LocalizationPackages;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.AddonHandlers.MainMenu;
using Echoglossian.NativeUI.Helpers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text;
using Lumina.Text.ReadOnly;
using Xunit;

namespace Echoglossian.Mock.Tests;

/// <summary>Replays a rich command tooltip through the native setter stub.</summary>
public sealed partial class NativeHudLayoutTests
{
    private static int categoryWrites;

    /// <summary>Runs the common writer and refresh callback against separate game buffers for one category.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public unsafe void PackageCategory_LiveAndRefreshBuffers_PreserveOnlyOwnedSeStrings(bool foreignWrite)
    {
        var setter = AtkValue.Addresses.SetManagedString.Value;
        try
        {
            AtkValue.Addresses.SetManagedString.Value = (nint)(delegate* unmanaged<AtkValue*, byte*, void>)&WriteCategory;
            categoryWrites = 0;
            var handler = new CategoryHandler();
            var original = new SeStringBuilder().PushColorType(77).Append("Character").PopColorType().ToReadOnlySeString();
            var target = new SeStringBuilder().PushColorType(500).AppendBold("Personagem").PopColorType().ToReadOnlySeString();
            var other = new SeStringBuilder().PushColorType(33).Append("Personagem").PopColorType().ToReadOnlySeString();
            var source = new DbFirstGameWindowPayload(new() { [3] = "Character" }, [], new(StringComparer.Ordinal));
            var translated = new DbFirstGameWindowPayload(new() { [3] = "Personagem" }, [], new(StringComparer.Ordinal))
            {
                FormattedAtkValues = new Dictionary<int, ReadOnlySeString> { [3] = target },
            };

            byte* first = stackalloc byte[256];
            byte* second = stackalloc byte[256];
            var live = new AtkValue { Type = AtkValueType.String, String = first };
            AtkValue* refresh = stackalloc AtkValue[4];
            refresh[3] = new AtkValue { Type = AtkValueType.ConstString, String = second };
            SetCategoryBytes(first, other.Data.Span);
            handler.Apply(ref live, source, translated);
            handler.Restore(1, ref live);
            Assert.Equal(0, categoryWrites);

            SetCategoryBytes(first, original.Data.Span);
            SetCategoryBytes(second, original.Data.Span);
            handler.Apply(ref live, source, translated);
            handler.ApplyTranslatedRefreshPayload(1, refresh, 4, source, translated);
            Assert.Equal(target.Data.ToArray(), live.String.AsSpan().ToArray());
            Assert.Equal(target.Data.ToArray(), refresh[3].String.AsSpan().ToArray());
            for (var i = 0; i < 1000; i++)
            {
                handler.Apply(ref live, source, translated);
                handler.ApplyTranslatedRefreshPayload(1, refresh, 4, source, translated);
            }

            handler.Restore(2, ref live);
            Assert.Equal(2, categoryWrites);
            SetCategoryBytes(first, original.Data.Span);
            handler.Apply(ref live, source, translated);
            Assert.Equal(3, categoryWrites);
            if (foreignWrite)
            {
                SetCategoryBytes(first, other.Data.Span);
            }

            handler.Restore(1, ref live);
            handler.Restore(1, ref live);
            Assert.Equal(foreignWrite ? 3 : 4, categoryWrites);
            Assert.Equal((foreignWrite ? other : original).Data.ToArray(), live.String.AsSpan().ToArray());
        }
        finally
        {
            AtkValue.Addresses.SetManagedString.Value = setter;
        }
    }

    /// <summary>Exposes the common native-mode dispatch without loading or registering a live addon.</summary>
    private sealed class CategoryHandler() : MainCommandHandler(new Config(), null!, null!)
    {
        /// <summary>Writes one live slot under the same owner as the separate refresh buffer.</summary>
        internal void Apply(ref AtkValue value, DbFirstGameWindowPayload original, DbFirstGameWindowPayload translated)
        {
            Assert.True(this.TryApplyFormattedAtkValue(1, 3, ref value, original, translated));
        }

        /// <summary>Simulates the base handler releasing an applied label.</summary>
        internal void Restore(nint owner, ref AtkValue value) => this.RestoreFormattedAtkValue(owner, 3, ref value);
    }

    /// <summary>Simulates the copying setter with the same NUL termination as the native API.</summary>
    [UnmanagedCallersOnly]
    private static unsafe void WriteCategory(AtkValue* value, byte* text)
    {
        categoryWrites++;
        value->Type = AtkValueType.ManagedString;
        SetCategoryBytes(value->String.Value, MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text));
    }

    /// <summary>Copies one simulated category into a caller-owned test buffer.</summary>
    private static unsafe void SetCategoryBytes(byte* buffer, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 256)
        {
            bytes.CopyTo(new Span<byte>(buffer, 256));
            buffer[bytes.Length] = 0;
        }
    }

    /// <summary>Checks original formatting, reapplication and foreign writes with identical visible text.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public unsafe void PackageTooltip_StyledNode_WritesOnlyOnDriftAndRestoresOnlyOwnedBytes(bool foreignWrite)
    {
        var setter = AtkTextNode.Addresses.SetText.Value;
        try
        {
            AtkTextNode.Addresses.SetText.Value = (nint)(delegate* unmanaged<AtkTextNode*, byte*, void>)&WriteTitle;
            titleWrites = 0;
            var node = new AtkTextNode();
            byte* buffer = stackalloc byte[256];
            node.NodeText.StringPtr = buffer;
            node.NodeText.BufSize = 256;
            var source = new SeStringBuilder().PushColorType(77).Append("Open").PopColorType().ToReadOnlySeString();
            var target = new SeStringBuilder().PushColorType(500).AppendBold("Abrir").PopColorType().ToReadOnlySeString();
            var other = new SeStringBuilder().PushColorType(33).Append("Abrir").PopColorType().ToReadOnlySeString();
            SetNodeBytes(&node, source);
            Assert.True(PackageSeString.TryBind(PackageSeString.Decode(target.Data.ToArray()), source, out var formatted));
            var native = Assert.IsType<PackageSeString.Display>(formatted!.Resolve()).Native;
            Assert.Null(PackageTooltipNode.Prepare(&node, "Different", "Abrir", native, null));
            Assert.Null(PackageTooltipNode.Prepare(&node, "Open", "Wrong", native, null));
            var edit = Assert.IsType<PackageTooltipNode>(PackageTooltipNode.Prepare(&node, "Open", "Abrir", native, null));
            Assert.Equal(0, titleWrites);
            edit.Apply(&node);
            Assert.Equal(target.Data.ToArray(), node.NodeText.AsSpan().ToArray());
            Assert.True(node.OriginalTextPointer.Value == node.NodeText.StringPtr.Value);
            for (var i = 0; i < 1000; i++)
            {
                Assert.Same(edit, PackageTooltipNode.Prepare(&node, "Open", "Abrir", native, edit));
                edit.Apply(&node);
            }

            Assert.Equal(1, titleWrites);
            SetNodeBytes(&node, source);
            edit.Apply(&node);
            Assert.Equal(2, titleWrites);
            if (foreignWrite)
            {
                SetNodeBytes(&node, other);
                Assert.Null(PackageTooltipNode.Prepare(&node, "Open", "Abrir", native, edit));
            }

            edit.Restore(&node);
            edit.Restore(&node);
            Assert.Equal(foreignWrite ? 2 : 3, titleWrites);
            Assert.Equal((foreignWrite ? other : source).Data.ToArray(), node.NodeText.AsSpan().ToArray());
        }
        finally
        {
            AtkTextNode.Addresses.SetText.Value = setter;
        }
    }

    /// <summary>Simulates the game setting a formatted field without incrementing the plugin write count.</summary>
    private static unsafe void SetNodeBytes(AtkTextNode* node, ReadOnlySeString text)
    {
        var buffer = new Span<byte>(node->NodeText.StringPtr.Value, (int)node->NodeText.BufSize);
        text.Data.Span.CopyTo(buffer);
        buffer[text.Data.Length] = 0;
        node->NodeText.BufUsed = text.Data.Length + 1;
        node->OriginalTextPointer = node->NodeText.StringPtr;
    }
}
