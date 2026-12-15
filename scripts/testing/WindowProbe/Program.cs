using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WindowProbe;

internal static class Program
{
    private static readonly string[] Checks = ["Window binding", "Process samples", "Manager UI Automation",
        "ChatGPT UI Automation", "Warning layout", "Manager scroll and background paint", "Synthetic ChatGPT scroll and background paint"];

    // A hidden, time-bounded helper isolates providers that block. It never owns either application.
    [MTAThread]
    private static int Main(string[] args)
    {
        if (args is ["--visual", var fixture, var assembly, var output, var idle] &&
            int.TryParse(idle, out var seconds) && seconds is >= 1 and <= 3600)
            return VisualRunner.Run(fixture, assembly, output, seconds);
        if (args.Length != 0)
            return 1;
        var results = new List<Finding>();
        try
        {
            var request = JsonSerializer.Deserialize<Request>(Console.In.ReadToEnd()) ?? throw new Unavailable("Missing request.");
            Guard.Validate(request);
            var desktops = (IVirtualDesktopManager)new VirtualDesktopManager();
            using var manager = new BoundWindow(request.Windows.Manager, request, true, desktops);
            using var chat = new BoundWindow(request.Windows.ChatGpt, request, false, desktops);
            Guard.CheckDesktop(chat.Desktop, false, manager.Desktop);
            void ValidatePair()
            {
                manager.Revalidate();
                chat.Revalidate();
            }
            ValidatePair();
            var binding = new Binding(manager.Identity, chat.Identity, request.Windows.DataDirectory,
                manager.Desktop, request.Source, true);
            results.Add(new(Checks[0], "Passed", Data: new
                { ManagerVersion = manager.Identity.Version, ChatGptVersion = chat.Identity.Version, request.Reuse }));
            void Observe(int index, Func<object> test)
            {
                ValidatePair();
                results.Add(Inspection.Observe(Checks[index], test));
            }
            Observe(1, () => Measure(manager, chat, request.SampleSeconds));
            Observe(2, () => Inspection.Inventory(manager, request.ControlIds));
            Observe(3, () => Inspection.Inventory(chat, null));
            Observe(4, () => Inspection.Warning(manager));
            if (request.ManagerScroll)
                Observe(5, () => Inspection.Scroll(manager, true));
            else
                results.Add(new(Checks[5], "NotRun", "Manager scroll requires explicit opt-in."));
            if (request.SyntheticChatScroll)
                Observe(6, () => Inspection.Scroll(chat, false));
            else
                results.Add(new(Checks[6], "NotRun", "ChatGPT scroll requires a designated synthetic document and opt-in."));
            ValidatePair();
            Console.Write(JsonSerializer.Serialize(new { Binding = binding, Results = results }));
            return 0;
        }
        catch (Exception error) when (Inspection.IsProviderError(error) || error is JsonException)
        {
            var reason = error is Unavailable ? error.Message : $"Cannot verify background windows ({error.GetType().Name}).";
            Console.Write(JsonSerializer.Serialize(new { Results = Interrupted(results, reason) }));
            return 2;
        }
        catch (Exception)
        {
            Console.Write(JsonSerializer.Serialize(new { Results = new[] { new Finding(Checks[0], "Failed", "Window probe failed.") } }));
            return 1;
        }
    }

    internal static IEnumerable<Finding> Interrupted(IReadOnlyList<Finding> previous, string reason)
    {
        // A disappearing target invalidates observations, never a recorded failure.
        foreach (var name in Checks)
        {
            var observed = previous.FirstOrDefault(r => r.Name == name);
            yield return observed is { Outcome: "Failed" } ? observed : new Finding(name, "NotRun", reason);
        }
    }

    private static object Measure(BoundWindow manager, BoundWindow chat, int seconds)
    {
        var m = manager.Sample();
        var c = chat.Sample();
        var watch = Stopwatch.StartNew();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        var m2 = manager.Sample();
        var c2 = chat.Sample();
        watch.Stop();
        object Delta((TimeSpan Cpu, long Working, long Private, int Handles) start,
            (TimeSpan Cpu, long Working, long Private, int Handles) end) => new
        {
            CpuPercent = Math.Round(100 * (end.Cpu - start.Cpu).TotalSeconds / watch.Elapsed.TotalSeconds / Environment.ProcessorCount, 3),
            WorkingBytes = end.Working, PrivateBytes = end.Private, PrivateDeltaBytes = end.Private - start.Private,
            Handles = end.Handles, HandleDelta = end.Handles - start.Handles
        };
        return new { Scope = "Only the two bound processes. Excludes child renderers, GPU and VRAM.",
            Seconds = watch.Elapsed.TotalSeconds, Manager = Delta(m, m2), ChatGpt = Delta(c, c2) };
    }
}
