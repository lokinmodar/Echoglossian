// <copyright file="NativeHudLayoutTests.PackageCategory.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.AddonHandlers.MainMenu;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text;
using Lumina.Text.ReadOnly;
using Xunit;

namespace Echoglossian.Mock.Tests;

/// <summary>Replays native category writes through a simulated ATK setter.</summary>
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
}
