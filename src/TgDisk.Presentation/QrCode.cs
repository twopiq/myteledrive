using QRCoder;

namespace TgDisk.Presentation;

/// <summary>QR matritsa generatori (grafika kutubxonasiz): true — to'q modul. Quiet zone (4 modul) qo'shilgan.</summary>
public static class QrCode
{
    public static bool[,] Matrix(string text, int quietZone = 4)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var src = data.ModuleMatrix;
        int n = src.Count, size = n + quietZone * 2;
        var m = new bool[size, size];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                m[y + quietZone, x + quietZone] = src[y][x];
        return m;
    }
}
