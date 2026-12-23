using System.Diagnostics;
using TinyHand.Overlay;

namespace TinyHand.Input;

/// <summary>
/// One way to get global keys. On X11 an app may simply grab them; on Wayland only the desktop can
/// hand them out, and every desktop does that differently. Called on one thread at a time.
/// </summary>
internal abstract class ShortcutSource : IDisposable
{
    public abstract string Name { get; }

    /// <summary>Esc works without taking the keyboard away from the app being presented.</summary>
    public virtual bool HasEscape => false;
    /// <summary>So does holding the interact key.</summary>
    public virtual bool HasInteract => false;

    /// <summary>Take the two shortcuts. False when something else owns one of them.</summary>
    public abstract bool Bind(Shortcut toggle, Shortcut clear);
    public abstract void Unbind();

    /// <summary>The pointer went on or off: Esc and the interact key are only needed while it is on.</summary>
    public virtual void SetActive(bool active) { }

    public virtual void Dispose() { }
}

/// <summary>X11: the overlay grabs keys itself, Esc and the interact key included.</summary>
internal sealed class X11Shortcuts(OverlayEngine engine) : ShortcutSource
{
    public override string Name => "x11";
    public override bool HasEscape => true;
    public override bool HasInteract => true;

    public override bool Bind(Shortcut toggle, Shortcut clear) =>
        engine.Ask(b => b.RegisterShortcuts(toggle, clear), true) ?? true;

    public override void Unbind() => engine.Post(b => b.UnregisterShortcuts());
}

/// <summary>Small helpers for running a desktop's own command line tools.</summary>
internal static class Tools
{
    public static bool Exists(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => d.Length > 0 && File.Exists(Path.Combine(d, program)));

    /// <summary>What the program printed, or null when it is missing, fails or hangs.</summary>
    public static string? Run(string program, params string[] args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(program, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(3000))
            {
                p.Kill();
                return null;
            }
            return p.ExitCode == 0 ? output.Result.Trim() : null;
        }
        catch (Exception e)
        {
            Log.Write($"{program} failed: {e.Message}");
            return null;
        }
    }
}
