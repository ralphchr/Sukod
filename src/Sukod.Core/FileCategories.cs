using System.Collections.Frozen;

namespace Sukod.Core;

/// <summary>Sorts files into categories by their extension.</summary>
internal static class FileCategories
{
    private static readonly FrozenDictionary<string, FileCategory>.AlternateLookup<ReadOnlySpan<char>> ByExtension =
        new (FileCategory Category, string Extensions)[]
        {
            (FileCategory.Pictures,
                "jpg jpeg jpe jfif png gif bmp dib webp heic heif avif jxl jp2 tif tiff ico cur svg svgz psd psb ai eps "
                + "xcf kra raw dng cr2 cr3 crw nef nrw arw srf sr2 orf rw2 raf pef srw x3f tga dds exr hdr"),
            (FileCategory.Videos,
                "mp4 m4v mkv webm avi mov qt wmv asf flv f4v mpg mpeg mpe m2v m2ts mts vob ogv 3gp 3g2 divx rm rmvb mxf"),
            (FileCategory.Audio,
                "mp3 m4a m4b m4r aac flac wav wave ogg oga opus wma aif aiff aifc alac ape wv mka mid midi amr ac3 dts "
                + "caf ra dsf dff"),
            (FileCategory.Documents,
                "pdf doc docx docm dot dotx odt ott rtf txt md tex xls xlsx xlsm xlsb xlt xltx ods csv tsv ppt pptx pptm "
                + "pps ppsx pot potx odp odg epub mobi azw azw3 fb2 djvu xps oxps pages numbers key one onepkg pub vsd "
                + "vsdx msg eml pst ost mbox ics vcf wps"),
            (FileCategory.Archives,
                "zip zipx 7z rar tar gz tgz bz2 tbz tbz2 xz txz zst tzst lz lz4 lzma lzh lha br z cab arj ace iso img "
                + "dmg vhd vhdx vmdk vdi qcow2 wim esd swm bak"),
            (FileCategory.Apps,
                "exe msi msix msixbundle appx appxbundle msp msu com scr apk apks apkm xapk aab obb dex odex vdex oat "
                + "jar deb rpm appimage"),
            (FileCategory.Code,
                "c h cc cpp cxx hpp hxx cs csproj sln slnx vb fs java kt kts scala groovy gradle py pyc pyw ipynb rb php "
                + "pl lua r js mjs cjs jsx ts tsx vue svelte css scss sass less html htm xhtml xml xaml axaml xsl json "
                + "jsonc json5 yaml yml toml ini cfg conf sql sh bash zsh bat cmd ps1 psm1 go rs swift m mm dart asm s "
                + "glsl hlsl shader map wasm patch diff"),
            (FileCategory.System,
                "dll sys drv ocx cpl mui cat inf pnf mum manifest efi etl evtx evt dmp mdmp lnk url tmp temp log blf "
                + "regtrans-ms dat pf so lib obj o a pdb ttf otf ttc woff woff2 fon"),
        }
        .SelectMany(group => group.Extensions.Split(' '), (group, extension) => ("." + extension, group.Category))
        .ToFrozenDictionary(pair => pair.Item1, pair => pair.Category, StringComparer.OrdinalIgnoreCase)
        .GetAlternateLookup<ReadOnlySpan<char>>();

    public static FileCategory Of(ReadOnlySpan<char> name) =>
        ByExtension.TryGetValue(Extension(name), out var category) ? category : FileCategory.Other;

    /// <summary>The extension with its dot, or nothing. Names such as ".nomedia" have no extension.</summary>
    public static ReadOnlySpan<char> Extension(ReadOnlySpan<char> name)
    {
        var dot = name.LastIndexOf('.');
        var extension = dot > 0 && dot < name.Length - 1 ? name[dot..] : [];
        // "1. a title with words" is a name with a dot in it, not a file type
        return extension.Contains(' ') ? [] : extension;
    }
}
