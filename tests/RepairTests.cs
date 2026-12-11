using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using NvidiaFpsRepair;

internal static class RepairTests
{
    private static int failures;

    private sealed class RecordingHost : IServiceRepairHost
    {
        public readonly List<string> Calls = new List<string>();
        public string Failure;
        private int gameChecks;

        private void Record(string name)
        {
            Calls.Add(name);
            if (name == Failure)
                throw new Win32Exception(5, name);
        }

        public void CheckGames() { Record(++gameChecks == 1 ? "games" : "recheck"); }
        public void CheckInstall() { Record("install"); }
        public void StopService() { Record("stop"); }
        public void StartService() { Record("start"); }
        public bool CollectorRunning() { Record("collector"); return true; }
        public void RestoreIfStopped() { Record("restore"); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Test(string name, Action action)
    {
        try
        {
            action();
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            failures++;
            Console.Error.WriteLine("FAIL " + name + ": " + ex.Message);
        }
    }

    private static void CheckFlow(string failure, string expected)
    {
        var host = new RecordingHost { Failure = failure };
        try
        {
            RepairFlow.Run(host);
            Require(failure == null, "Expected a failure from " + failure);
        }
        catch (Win32Exception ex)
        {
            Require(failure != null && ex.Message == failure, "Unexpected error: " + ex.Message);
        }
        string actual = String.Join(" ", host.Calls);
        Require(actual == expected, "Expected " + expected + ", got " + actual);
    }

    private static int RunExe(string args)
    {
        var start = new ProcessStartInfo(typeof(App).Assembly.Location, args) {
            UseShellExecute = false, CreateNoWindow = true
        };
        using (var child = Process.Start(start))
        {
            if (!child.WaitForExit(15000))
            {
                child.Kill();
                throw new TimeoutException("CLI did not exit");
            }
            return child.ExitCode;
        }
    }

    private static void CheckSelfTest(string directory)
    {
        string report = Path.Combine(directory, "test report.txt");
        Require(RunExe("--self-test \"" + report + "\"") == 0, "Self-test exited with an error");
        var lines = File.ReadAllLines(report);
        Require(lines.Any(line => line.StartsWith("PASS:")), "Missing self-test results");
        foreach (string line in lines) Console.WriteLine("  " + line);
    }

    private static void CheckIcon(Icon actual, string iconPath)
    {
        Require(actual != null, "Missing icon");
        using (var expected = new Icon(iconPath, actual.Size))
        using (var reference = expected.ToBitmap())
        using (var bitmap = actual.ToBitmap())
        {
            Require(reference.Size == bitmap.Size, "Unexpected icon size");
            int different = 0;
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                {
                    Color a = reference.GetPixel(x, y), b = bitmap.GetPixel(x, y);
                    if (!(a.A == 0 && b.A == 0) && a.ToArgb() != b.ToArgb()) different++;
                }
            Require(different == 0, different + " pixels differ from app.ico");
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string scratch = args[0], iconPath = args[1];
        Test("packaged self-test writes a report", () => CheckSelfTest(scratch));
        Test("unknown CLI flag returns exit code 2", () => Require(RunExe("--unknown") == 2, "Wrong exit code"));
        Test("service calls occur in order", () => CheckFlow(null, "games install stop recheck start collector restore"));
        Test("game check fails before service access", () => CheckFlow("games", "games"));
        Test("installation failure skips stop", () => CheckFlow("install", "games install"));
        Test("stop failure triggers recovery", () => CheckFlow("stop", "games install stop restore"));
        Test("late game check triggers recovery", () => CheckFlow("recheck", "games install stop recheck restore"));
        Test("start failure skips collector probe and triggers recovery", () => CheckFlow("start", "games install stop recheck start restore"));
        Test("collector probe error triggers recovery", () => CheckFlow("collector", "games install stop recheck start collector restore"));
        Test("mixed case and full path identify Apex", () => Require(Safety.IsBlocker(@"C:\Games\R5APEX_DX12.EXE"), "Game missed"));
        Test("similar executable names are allowed", () => Require(!Safety.IsBlocker("r5apex_dx12.exe.old") && !Safety.IsBlocker("beservice-helper.exe"), "False match"));
        Test("packaged EXE icon matches asset", () => {
            using (var icon = Icon.ExtractAssociatedIcon(typeof(App).Assembly.Location)) CheckIcon(icon, iconPath);
        });
        Test("window icon matches asset", () => {
            using (var form = new RepairWindow()) CheckIcon(form.Icon, iconPath);
        });
        return failures == 0 ? 0 : 1;
    }
}
