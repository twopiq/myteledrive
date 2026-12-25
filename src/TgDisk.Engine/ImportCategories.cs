namespace TgDisk.Engine;

/// <summary>Import qilingan Telegram fayllarini kengaytma bo'yicha toifalarga ajratadi (papka nomlari = toifa nomlari).</summary>
public static class ImportCategories
{
    public const string Photos = "Rasmlar", Videos = "Videolar", Music = "Musiqa", Documents = "Hujjatlar", Programs = "Dasturlar", Archives = "Arxivlar", Other = "Boshqa";
    public static readonly string[] All = [Photos, Videos, Music, Documents, Programs, Archives, Other];

    private static readonly Dictionary<string, string> Map = Build();

    private static Dictionary<string, string> Build()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string cat, string exts) { foreach (var x in exts.Split(' ')) d["." + x] = cat; }
        Add(Photos, "jpg jpeg png gif bmp webp heic heif tif tiff svg raw cr2 nef dng ico");
        Add(Videos, "mp4 mkv avi mov wmv webm flv m4v mpg mpeg 3gp ts");
        Add(Music, "mp3 flac wav ogg oga m4a aac wma opus amr mid midi");
        Add(Documents, "pdf doc docx xls xlsx ppt pptx odt ods odp txt rtf csv md epub fb2 djvu mobi json xml html htm");
        Add(Programs, "exe msi apk bat cmd ps1 sh jar appx msix dll iso dmg deb rpm");
        Add(Archives, "zip rar 7z tar gz tgz bz2 xz zst cab");
        return d;
    }

    public static string Of(string fileName) => Map.GetValueOrDefault(Path.GetExtension(fileName) ?? "", Other);

    /// <summary>Toifa papkasining barqaror ID'si (qurilmalar o'rtasida bir xil, takrorlanmaydi).</summary>
    public static Guid FolderId(string category) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("tgdisk-import-cat:" + category)));
}
