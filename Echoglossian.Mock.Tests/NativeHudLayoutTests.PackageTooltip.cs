// <copyright file="NativeHudLayoutTests.PackageTooltip.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using Echoglossian.LocalizationPackages;
using Echoglossian.NativeUI.Helpers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text;
using Lumina.Text.ReadOnly;
using Xunit;

namespace Echoglossian.Mock.Tests;

/// <summary>Replays a rich command tooltip through the native setter stub.</summary>
public sealed partial class NativeHudLayoutTests
{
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
