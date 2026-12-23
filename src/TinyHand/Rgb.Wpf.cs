namespace TinyHand;

internal readonly partial record struct Rgb
{
    public System.Windows.Media.Color ToMedia(byte alpha = 255) => System.Windows.Media.Color.FromArgb(alpha, R, G, B);
}
