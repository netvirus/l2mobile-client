using System;
using System.IO;
using System.Text;
using Godot;

// Crash report: an exception nobody caught (any thread, async void, a task) is written to user://crash.log before the app dies;
// on the next start Main shows the report (with "Copy") and moves it to user://crash_last.log.
// Read from the phone without the screen: adb shell "run-as org.l2mobile.client cat files/crash_last.log" (or crash.log before it was shown).
public static class CrashReport
{
    private const string Pending = "user://crash.log", Shown = "user://crash_last.log";
    private static int _writing;

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception, "unhandled" + (e.IsTerminating ? " (fatal)" : ""));
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception, "task"); e.SetObserved(); };
    }

    public static void Write(Exception? ex, string kind)
    {
        if (System.Threading.Interlocked.Exchange(ref _writing, 1) == 1) return;
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {kind}");
            sb.AppendLine($"{OS.GetName()} {OS.GetModelName()} godot {Engine.GetVersionInfo()["string"]}");
            sb.AppendLine($"thread {System.Environment.CurrentManagedThreadId}, memory {OS.GetStaticMemoryUsage() / 1048576} MB");
            sb.AppendLine(ex?.ToString() ?? "(no exception object)");
            // the last lines of the packet log: what the player was doing (position, taps)
            try
            {
                string log = ProjectSettings.GlobalizePath("user://packets.log");
                if (File.Exists(log))
                {
                    var lines = File.ReadAllLines(log);
                    sb.AppendLine("--- last log lines");
                    for (int i = Math.Max(0, lines.Length - 12); i < lines.Length; i++) sb.AppendLine(lines[i].Length > 220 ? lines[i][..220] : lines[i]);
                }
            }
            catch (Exception) { }
            File.AppendAllText(ProjectSettings.GlobalizePath(Pending), sb.ToString() + System.Environment.NewLine);
        }
        catch (Exception) { }
        finally { System.Threading.Interlocked.Exchange(ref _writing, 0); }
    }

    /// <summary>The report of the previous run, if it crashed (null otherwise); moves it to crash_last.log so it shows once.</summary>
    public static string? TakePending()
    {
        try
        {
            string p = ProjectSettings.GlobalizePath(Pending);
            if (!File.Exists(p)) return null;
            string text = File.ReadAllText(p);
            File.Move(p, ProjectSettings.GlobalizePath(Shown), true);
            return text.Length > 6000 ? text[..6000] : text;
        }
        catch (Exception) { return null; }
    }

    public static void Show(Node host, string text)
    {
        var dialog = new AcceptDialog { Title = "The game closed with an error", OkButtonText = Lang.T("Close"), Exclusive = false };
        var box = new VBoxContainer();
        box.AddChild(new Label { Text = Lang.T("The game crashed last time. The report is in crash_last.log."), AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(520, 0) });
        var body = new TextEdit { Text = text, Editable = false, CustomMinimumSize = new Vector2(520, 260) };
        box.AddChild(body);
        var copy = new Button { Text = Lang.T("Copy") };
        copy.Pressed += () => DisplayServer.ClipboardSet(text);
        box.AddChild(copy);
        dialog.AddChild(box);
        host.AddChild(dialog);
        dialog.PopupCentered();
    }
}
