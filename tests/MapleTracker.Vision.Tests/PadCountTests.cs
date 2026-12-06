using System.IO.Compression;
using MapleTracker.Vision.Imaging;
using MapleTracker.Vision.Readers;

namespace MapleTracker.Vision.Tests;

/// <summary>
/// The controller pad's counts on the player's frames of 2026-12-06 (1920×1080 stretched from 1366×768; Orange Potions
/// on the Equipment button, no trigger held), read by eye: 192, 205, 204. The whole session they read as '???': the
/// pad's slots don't look like quick slots. Each crop is the copy's pixels at (906, 632), 44×37 (no names in them).
/// </summary>
public class PadCountTests
{
    private static readonly StretchModel Model = new(1920.0 / 1366, 1080.0 / 768);
    private const int OriginX = 906, OriginY = 632, SlotX = 912 - OriginX, SlotY = 635 - OriginY;

    [Theory]
    [InlineData(nameof(Count205), "205")]
    [InlineData(nameof(Count204), "204")]
    public void Reads_the_count_on_the_pad(string crop, string count)
    {
        var copy = Crop(crop == nameof(Count205) ? Count205 : Count204);
        var read = StretchedCountReader.Read(copy, SlotX, SlotY, OriginX, OriginY, Model, PotionBehind(), pad: true);
        Assert.Equal(count, read.Text);
        Assert.True(read.Error <= StretchedCountReader.PadMaxError, $"error {read.Error:0.0}");
        Assert.True(read.Margin >= StretchedCountReader.PadMinMargin, $"margin {read.Margin:0.00}");

        // Read as a quick slot it fits worse, and too badly for a quick slot's count (what happened all session).
        var asQuickSlot = StretchedCountReader.Read(copy, SlotX, SlotY, OriginX, OriginY, Model, PotionBehind());
        Assert.True(asQuickSlot.Error > read.Error);
        Assert.True(asQuickSlot.Error > StretchedCountReader.MaxError);
    }

    /// <summary>
    /// The potion behind the digits, as the engine draws the game data's icon there: here its right part as the 192
    /// frame shows it, past the digits (the game data isn't in the repository).
    /// </summary>
    private static (Frame, (int, int)) PotionBehind()
    {
        var icon = Crop(Count192).Crop(new PixelRect(SlotX + QuickSlotReader.IconLeft, SlotY + QuickSlotReader.IconTop,
            QuickSlotReader.IconWidth, QuickSlotReader.IconHeight));
        for (var y = 0; y < icon.Height; y++)
        for (var x = 0; x < icon.Width; x++)
            icon.Bgra[(y * icon.Width + x) * 4 + 3] = (byte)(x + QuickSlotReader.IconLeft < 22 ? 0 : 255);
        return (icon, (0, 0));
    }

    private static Frame Crop(string base64)
    {
        using var z = new ZLibStream(new MemoryStream(Convert.FromBase64String(base64)), CompressionMode.Decompress);
        using var rgb = new MemoryStream();
        z.CopyTo(rgb);
        var px = rgb.ToArray();
        const int w = 44, h = 37;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
            (bgra[i * 4], bgra[i * 4 + 1], bgra[i * 4 + 2], bgra[i * 4 + 3]) = (px[i * 3 + 2], px[i * 3 + 1], px[i * 3], 255);
        return new Frame(w, h, bgra);
    }

    private const string Count192 =
        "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" +
        "w78ABHkXWA==";

    private const string Count205 =
        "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";

    private const string Count204 =
        "eNqtmAlUU1caxxnsdKZjR0UWRbRWFlmz73lJ3sLLAgnZIAEBEQqioq1VVHBUcENwR6qyrwJFgohAZAdBEBSwiCNiXdopWnCrqFVR" +
        "kM4NqG0ZdXrmzD3/c897L8l7v/P/vvvd7wXHwRAJcRGOC4VCEYy6E9iQA4tpQyHbUkjzKSQ7CsmeTLIHM/U3mnBKJTlQSY5UshON" +
        "4kQjE5kUIov6FjGpNCZRxpgloc7GHUxxsjlOno07WowBeMhwiUgIJpTB58MoCmOYAMEYbBaDzWRz2BwOG4I4XMgwjwlcATOLy2VD" +
        "XBY0dp03JgGPAws4GAzhKCTEXgscIxCOQCjMhflsgMGkzEYdTDGChauTFUYwAwwig4QwhtP5EA9FcCEuFkvkcpVQ7IaLwKFE4iZx" +
        "Nww3wyQdO3B7cz5+RQqGh1Qql0kVHlJPhVSj8tCq5b9KJVfLZWKMj8M8AZ9NYbhApFmQgxXsbAE5TBfhMjkuRFFXApsDHAAREYkk" +
        "gcFLE4+UFJ48ratszi9t2J2Yuz0+Dcx5J+qLKpsnqur1/FrHqloMqv5VuormlPwyfz8/MQ4DDB6f7UIjQnYzufazUKKpcMwHASpx" +
        "ZnEQDBOL3fwDQxLSC6vOXBy4//D2vcGTVdVeGgUE0ZQqj6Likpa29o5vuu/cH3zw+Okf1627g3XneuJT8xcFBYkxWCDgONIorPkz" +
        "EBdzDCTG2BCgmDOLDRhUntrDuaX65u57gz8/f/6865vzShkcEyk8GOO+MpjLYToxGHSNRtPd3T08PPzLHx4vR0cfPHpy4tQ3X2UW" +
        "yWXuIG2cqBSB/UzUZRbH1hTHcNwV58GwE5OFIJinxjuzuK6q9dJPg4/r62vCQjW7o8S5X6lzDqjiIvEtazzqaitqa2tXrl595syZ" +
        "Z8+e/XGMp0Mvyk93pxSclEndQfYCBsjWgmljyppr4sp1RVGwBNiODAaCoJ5e2nGGazf+5aOVbV6Df33Y80iCKj5aEheB7dmkKj2h" +
        "u/njj6V1daFLl169evV/YAAJzeWwHagUoo25/SfTbM2n8sGSEwi4DJYTnQEjiMrrlQ+9315HeJTY9Xh2vHJ/lDhmDX/TCmJMhCgv" +
        "N6NvYKD9yhWNv3+5Xn/p9bh+/frQ0NB/ZUj+Wi8Siphspi2ZbGFmYjXtw+lTJ3N4fAaoATTIic4SwCjIh1c+fPcvL5Xb50GcnZHo" +
        "9nBoQ5hz5FL7TeFoWmZy17VrHTdurIqJlXp6arRab29vT40mbMWKU6dOAZJ3BegNg1AkAbYDBlPTaVP/MunDycY8Op9BY1BodAfg" +
        "Awy/YRh8/KSpqRFHGF+GkNevoESEESJW8iK3rt6ZnFTW3FzT0ZmoK9+Wmtl79er3P/zQ0durq6yUKhQyuby1tXVkZOSdsThaIVeo" +
        "+AjqzGZxeXQLM9PJf/uISWMxaTQyjeZAp/N/w/D4yRBIfswV37xr95Y9O6J2bt62f8fO5ERdbZ3+TFt1e3tpc9vxU21Png2Njo4O" +
        "DQ9/f+9eU2dn4pEjq9eta2tr+0833jAoVGoBChg4GCYV8sUgNAwaxKcxqAYfJjL09PSoNd7Re1ISck4kFpQfra4rbmgsa24tqGqq" +
        "aDvX0HXhYt+tZy+GR16+HH758sXIyNPh4Ut9fakFBd6+vufPn5+weCcwOBnKkYdEJFMp1TQaHcSCTIMc6EzB7xlevHjR1dXl47co" +
        "PHr3lviMhLyyJF1l2rHazJJ6/Zlzpy5cuHjz5tU7d67dvds3OAisGP3ll2fDw9f6+/PKysJWrgTpAe7wllio1DwYMLBhTIjjcolY" +
        "SqPQgMg0BsiHCT6AH4Iy1dR02n9RkEiqDIzctv5QRkJ+edqxuqK6c9XtnQCjsbu7pafn8o8/3nnw4PnICIjLk+fPr9y6lZyXt2T5" +
        "8m+6ut4sljcMHko1/xWDKw72SlxFodAojjQihWZvYEAnMIABLB0YGOjo7OQL3YI27ohKy04srCysbq1trGhsKgNqaipvaTl5vrP+" +
        "7sC3oz/f/mVk6PnQ4yvXuvNLj/svWtTS0jKeor/JSaUAQZxYLB4CiiKOYHJQfJ1oDDA7M0EskP9kGB83b97EJZK4lPS4rJyMrDR9" +
        "QWLPblZfjM2t1+qPtf1pP3H4WMDIdxWj9zqeNGy/1laUdnDr6tVfjKfo6xpV4aFQ81HEhc0GuySRwyWCPZ/L4wlgUKtBIBAUfQ+D" +
        "2N398JEjuRkJjZvol6Osbkf++acIo98p8k+Dm6c+ypaO9NWPXtI9Lwy8sYedvneNj++C9o6Oh4+fvPJBqUYxVxjFwAoVIChoWLxg" +
        "dwwSoKBMj433M6SlH2hbb//tmg/ujD10MMLo4UT96eGGv/681364defoFd3gXmLzFigtKynws88uXrr8Kh/kalcMA7mAoRjOR7WI" +
        "tFpXquIIETZvHEOlfi9D6r62VTN7vjTuX2NgeBZh9Pxterp+0qME0rO6TXeLw9rjoJryjIWL/CuqakoaOg0+yFWAAHQsAOAz5YLT" +
        "5TVVe9O2LfpSRhHAYxgqlTbz2FsY+vv7F/j779u3o3gFrXyhydnQDy6vMv4h3PjWmPrDjW+vMb691qD+tUbfrzX6LnLSre2Wg7kL" +
        "L25xadjonLA/GsFFyQUV47EADrhCyBL1wqaSijOphdWxSUVR+yM8Q1B7OuizxmNxoqGz43zXhbFx+fJlkFFgpVdVVSmUirgNYfu9" +
        "bOLdJsfLPz7i8/cCvymFflPK/KfUh0xpDJ1SH/pxoe+kYl+jS18a9Uca399sdiNiWsday7TD20k0xuG88vF1gUACNzp8uqz6bO6J" +
        "2l2pNXHJ+u2Htvp/jtpQYYgPGNJ01buTcmVyJTw2tFpte3s7WKGAh0ank8lEurMNzeETlGi1QTw90cskWWOSpjEp8DbR+Zgc8jQR" +
        "Ec0psyaV+RtdCzcCaXM7wvhq9IzMpF8ZPOQqmMOXUuArHRda03UA4FcGayr4CDz6HzHxIUtXZGVlHx8bOTk5kZGRjY2N5eXlfn5+" +
        "2dmvrqemJPkrUIBxUG3ASFJPixVPD9VK0lOTnebNyNYYty8zuh5u1L/+w6txpIQ9G6QKVZquarxGIRzB2xmAD1w+aDcZLG5MzI6A" +
        "gAClUgm6ZdBWJyYmurq6guOsrKzx3o9KpcpksqzMdIxotVUyBbixQWzqg1NOHC8G/RXBbna65qOG0A/Ohxldjpqlz41dGOBbWn7y" +
        "eL0hJz1UgAH4IHg7A8SHIN6n1nYgbc61t/f19TU3N/N4vNzcXGtrayKRWFpayufzk5OT2Ww2nU7X6/UgKBvwv0eJTXxlgsOHDqpU" +
        "Kp1OR7Cdneo1pSZ0SsOyvzZtJCWmxAcFB/+zp/dNrX6fDxAMYrEtPi1LV3Hn3k+9vb01NTWeWi3wQSAQ0BmM46WlYAGfPXsWhEYu" +
        "l5fp9eT5c0LYJt4SdnTURkBLIBBy8/MdrWdHYx+XB5md3MA9HLNi8ZLFp5ubHzx89LpWq2Huexj46rF1Ud7UdbbjvFLl6S5XJGZn" +
        "r1y1qqSkRCqX55eUgncQkJygXKg12qNl+jlzrCgu9kfLyt3lyjlz53EFSG5xCYFEps/5OM3X+fC+6JDFweM714NHT8uaLvwBH8C6" +
        "8E49Wrn9QOaCoKW7DmXtPJgRELyksrahq/uSu1ydmFfK5cONp1suXOyRKjxTCvQzLK3mzrPJ1OlT8k8cyirKOlbVdPGHvUlHyFT6" +
        "4uAQLx/fkjL9wN37fQP369t7dbWd43s3+j4GAdhQoncnqQOWf7HlII0joDK5azfvSskv3ZOYxUEkMSmlTiR6xOa4qNj9bFgcm663" +
        "sJwzdZqJM4nq4Ey0d3KBxfJdmSfpHNh8hqUjgbp8bfSB9K9ziqsLK5uPVp8rrOkY62E8US7yHgYuF3IkMpZvy2GLNJbWjpbzHO0p" +
        "XDsCw2yG5XwCY/nmzPlknq0Lw5bAJPHcPt+WM28+gYuIYKHU1HzGR3+bPNva6Ysd+Zaf2GJuStWCoMBl4cvWRK/bum9Xcn7Gsbr8" +
        "itb49EIPhQqF3s6A2VBRSAASfuYcm8Ux+Ut26oK3541L/XmcudWnfFd3ntgrYGPK+MUF6xI4Qk+eq7tYoZUovQVCKZOHWlk7aVbu" +
        "srD61E3p7RMU9tnytSvWbYmMObAnpSC9qGZf6teBIcvEIjcUgqXUd64L8KI/zWQ6uMmsT+dbzh2XHTg1NbNQ+QQqtAFz7ZxnzrWb" +
        "+YmdtQMRl6o9/YK9/EOAtAtD1QuCpptZTLeYNd3M3Dtw6bLwjeGb4jbGfRX7VXZCVvHB7OM+fgHgNR683mK8tzMYfOCBBgdhs7ks" +
        "YAeTzSDRmEQalUCiOBGoLiQ+C+IyuSQHFxd7R8J8J6KjC4vCAFcgBgQxX4nqTCI5EqkuZAEE3q+FIkwscXXzcJMrPFRgFxCLJEIh" +
        "6KPFYMN6lw9gKwE72ivxYSkT9WCgMjoyLikNniB3qsBwQIXfzDIa+NrYl1//CgjcRMpCcQFm+KNn7D8fV+idOYnwBIbmArQWPCRI" +
        "pu1oaPnuYu//RU1l1b6oHIcQoatI9F4fYENDheEQvEy7qK6wtC3neGtG0f9FNQlZO4JWgecaMIAP/N8x/Bv7gokD";
}
