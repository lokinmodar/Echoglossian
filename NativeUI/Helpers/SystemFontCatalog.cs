// <copyright file="SystemFontCatalog.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Enumerates and resolves Windows font faces through the DirectWrite system collection.</summary>
internal static unsafe class SystemFontCatalog
{
  /// <summary>Returns the installed faces with names suitable for display and persistence.</summary>
  /// <returns>The installed faces sorted by family and face name.</returns>
  public static SystemFontSelection[] GetInstalledFaces()
  {
    var factory = CreateFactory();
    IDWriteFontCollection* collection = null;
    var faces = new List<SystemFontSelection>();
    try
    {
      Marshal.ThrowExceptionForHR(factory->GetSystemFontCollection(&collection, true));
      for (uint index = 0; index < collection->GetFontFamilyCount(); index++)
      {
        IDWriteFontFamily* family = null;
        Marshal.ThrowExceptionForHR(collection->GetFontFamily(index, &family));
        try
        {
          ReadFamily(family, faces);
        }
        finally
        {
          family->Release();
        }
      }
    }
    finally
    {
      if (collection != null)
      {
        collection->Release();
      }

      factory->Release();
    }

    return faces.Distinct()
        .OrderBy(face => face.FamilyName, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(face => face.FaceName, StringComparer.CurrentCultureIgnoreCase)
        .ToArray();
  }

  /// <summary>Creates an isolated DirectWrite factory owned by its caller.</summary>
  /// <returns>The factory with one owned COM reference.</returns>
  internal static IDWriteFactory2* CreateFactory()
  {
    IDWriteFactory2* factory = null;
    var id = IID.IID_IDWriteFactory2;
    Marshal.ThrowExceptionForHR(DirectX.DWriteCreateFactory(
        DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_ISOLATED,
        &id,
        (IUnknown**)&factory));
    return factory;
  }

  /// <summary>Opens the previously selected face from the current Windows font collection.</summary>
  /// <param name="factory">The calling rasterizer's DirectWrite factory.</param>
  /// <param name="selection">The persisted family and face.</param>
  /// <returns>A font face reference owned by the caller.</returns>
  internal static IDWriteFontFace* OpenFace(IDWriteFactory2* factory, SystemFontSelection selection)
  {
    IDWriteFontCollection* collection = null;
    IDWriteFontFamily* family = null;
    try
    {
      Marshal.ThrowExceptionForHR(factory->GetSystemFontCollection(&collection, false));
      uint familyIndex;
      BOOL exists;
      fixed (char* name = selection.FamilyName)
      {
        Marshal.ThrowExceptionForHR(collection->FindFamilyName(name, &familyIndex, &exists));
      }

      if (exists.Value != 0)
      {
        Marshal.ThrowExceptionForHR(collection->GetFontFamily(familyIndex, &family));
        for (uint index = 0; index < family->GetFontCount(); index++)
        {
          IDWriteFont* candidate = null;
          Marshal.ThrowExceptionForHR(family->GetFont(index, &candidate));
          try
          {
            if ((int)candidate->GetWeight() != selection.Weight ||
                (int)candidate->GetStretch() != selection.Stretch ||
                (int)candidate->GetStyle() != selection.Style ||
                !string.Equals(ReadFaceName(candidate), selection.FaceName, StringComparison.Ordinal))
            {
              continue;
            }

            IDWriteFontFace* face = null;
            Marshal.ThrowExceptionForHR(candidate->CreateFontFace(&face));
            return face;
          }
          finally
          {
            candidate->Release();
          }
        }
      }

      throw new FileNotFoundException("The selected Windows font face is no longer installed.");
    }
    finally
    {
      if (family != null)
      {
        family->Release();
      }

      if (collection != null)
      {
        collection->Release();
      }
    }
  }

  /// <summary>Adds the actual installed faces of one family to the picker catalogue.</summary>
  /// <param name="family">The Windows font family.</param>
  /// <param name="destination">The list being filled.</param>
  private static void ReadFamily(IDWriteFontFamily* family, List<SystemFontSelection> destination)
  {
    IDWriteLocalizedStrings* familyNames = null;
    Marshal.ThrowExceptionForHR(family->GetFamilyNames(&familyNames));
    string familyName;
    try
    {
      familyName = ReadName(familyNames);
    }
    finally
    {
      familyNames->Release();
    }

    for (uint index = 0; index < family->GetFontCount(); index++)
    {
      IDWriteFont* font = null;
      Marshal.ThrowExceptionForHR(family->GetFont(index, &font));
      try
      {
        if (font->GetSimulations() == DWRITE_FONT_SIMULATIONS.DWRITE_FONT_SIMULATIONS_NONE)
        {
          destination.Add(new SystemFontSelection(
              familyName,
              ReadFaceName(font),
              (int)font->GetWeight(),
              (int)font->GetStretch(),
              (int)font->GetStyle()));
        }
      }
      finally
      {
        font->Release();
      }
    }
  }

  /// <summary>Reads the stable name of a system face.</summary>
  /// <param name="font">The Windows font.</param>
  /// <returns>The face name.</returns>
  private static string ReadFaceName(IDWriteFont* font)
  {
    IDWriteLocalizedStrings* names = null;
    Marshal.ThrowExceptionForHR(font->GetFaceNames(&names));
    try
    {
      return ReadName(names);
    }
    finally
    {
      names->Release();
    }
  }

  /// <summary>Prefers a locale-independent English name when the collection supplies it.</summary>
  /// <param name="names">The available strings.</param>
  /// <returns>The display and lookup name.</returns>
  private static string ReadName(IDWriteLocalizedStrings* names)
  {
    uint index;
    BOOL exists;
    fixed (char* locale = "en-us")
    {
      Marshal.ThrowExceptionForHR(names->FindLocaleName(locale, &index, &exists));
    }

    if (exists.Value == 0)
    {
      index = 0;
    }

    uint length;
    Marshal.ThrowExceptionForHR(names->GetStringLength(index, &length));
    var text = new char[checked((int)length + 1)];
    fixed (char* output = text)
    {
      Marshal.ThrowExceptionForHR(names->GetString(index, output, (uint)text.Length));
    }

    return new string(text, 0, (int)length);
  }
}
