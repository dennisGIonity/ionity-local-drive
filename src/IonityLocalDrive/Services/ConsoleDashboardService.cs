using IonityLocalDrive.Api;

namespace IonityLocalDrive.Services;

/// <summary>
/// Fixed console dashboard for the host:
///   ┌ top    — startup report (addresses, storage, ports, www.ionity.co.za) — pinned
///   ├ middle — scrolling application log tail
///   └ bottom — blue PAIRING CODE line with live countdown — always pinned
/// Redraws once per second. Falls back to plain output when the console is
/// redirected (services, CI) or on any console failure.
/// </summary>
public sealed class ConsoleDashboardService : IHostedService
{
    private readonly LogBufferService _logs;
    private readonly PairingService _pairing;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public ConsoleDashboardService(LogBufferService logs, PairingService pairing)
    {
        _logs = logs;
        _pairing = pairing;
    }

    public Task StartAsync(CancellationToken _)
    {
        if (Console.IsOutputRedirected) return Task.CompletedTask;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken _)
    {
        if (_cts is null) return;
        _cts.Cancel();
        try { if (_loop is not null) await _loop; } catch { }
        try { Console.ResetColor(); Console.CursorVisible = true; Console.WriteLine(); } catch { }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        await Task.Delay(1500, ct).ContinueWith(_ => { }); // let startup output settle
        long lastLogId = 0;
        var tail = new LinkedList<(string Text, ConsoleColor Color)>();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (lastId, items) = _logs.TypedSnapshot(lastLogId);
                lastLogId = lastId;
                foreach (var (time, lvl, cat, msg) in items)
                {
                    var color = lvl is "Error" or "Critical" ? ConsoleColor.Red
                              : lvl == "Warning" ? ConsoleColor.DarkYellow
                              : ConsoleColor.DarkGray;
                    tail.AddLast(($"{time:HH:mm:ss} [{cat}] {msg}", color));
                    while (tail.Count > 80) tail.RemoveFirst();
                }
                Draw(tail);
            }
            catch { /* console resized mid-draw or unavailable — retry next tick */ }
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private static readonly string[] Logo =
    {
        @"  ██╗ ██████╗ ███╗   ██╗██╗████████╗██╗   ██╗",
        @"  ██║██╔═══██╗████╗  ██║██║╚══██╔══╝╚██╗ ██╔╝",
        @"  ██║██║   ██║██╔██╗ ██║██║   ██║    ╚████╔╝ ",
        @"  ██║██║   ██║██║╚██╗██║██║   ██║     ╚██╔╝  ",
        @"  ██║╚██████╔╝██║ ╚████║██║   ██║      ██║   ",
        @"  ╚═╝ ╚═════╝ ╚═╝  ╚═══╝╚═╝   ╚═╝      ╚═╝   ",
    };

    private void Draw(LinkedList<(string Text, ConsoleColor Color)> tail)
    {
        var width = Math.Max(60, Console.WindowWidth);
        var height = Math.Max(16, Console.WindowHeight);
        string Fit(string s) => s.Length >= width ? s[..(width - 1)] : s.PadRight(width - 1);

        Console.CursorVisible = false;
        Console.SetCursorPosition(0, 0);
        Console.BackgroundColor = ConsoleColor.Black;

        var used = 0;
        void Write(string s) { Console.WriteLine(Fit(s)); used++; }

        // ── top: IONITY CMD art logo (shown when the window is tall enough) ──
        var showLogo = height >= 26 && width >= 48;
        if (showLogo)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            foreach (var line in Logo) Write(line);
            Console.ForegroundColor = ConsoleColor.DarkCyan;
            Write("  LOCAL DRIVE — your Wi-Fi share, PasteZone & AI file hub          www.ionity.co.za");
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Write("  IONITY LOCAL DRIVE — host report                    www.ionity.co.za");
        }

        // ── fixed report ────────────────────────────────────────────────
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Write(new string('─', width - 2));
        Console.ForegroundColor = ConsoleColor.Gray;
        var reportBudget = Math.Max(3, height / 2 - used - 1);
        var reportRows = Math.Min(_logs.Report.Count, reportBudget);
        for (var i = 0; i < reportRows; i++)
            Write("  " + _logs.Report[i]);
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Write(new string('─', width - 2));

        // ── middle: scrolling log tail ───────────────────────────────────
        var logRows = Math.Max(1, height - used - 2);
        var lines = tail.ToArray();
        var start = Math.Max(0, lines.Length - logRows);
        for (var i = 0; i < logRows; i++)
        {
            var idx = start + i;
            if (idx < lines.Length)
            {
                Console.ForegroundColor = lines[idx].Color;
                Console.WriteLine(Fit("  " + lines[idx].Text));
            }
            else Console.WriteLine(Fit(""));
        }

        // ── bottom: pinned blue pairing line ─────────────────────────────
        var (code, secondsLeft) = _pairing.CurrentCode();
        Console.SetCursorPosition(0, height - 2);
        Console.BackgroundColor = ConsoleColor.DarkBlue;
        Console.ForegroundColor = ConsoleColor.White;
        var url = ActualPorts.Http == 80 ? "" : ":" + ActualPorts.Http;
        var ip = CertificateService.GetPrimaryLanIp()?.ToString() ?? "127.0.0.1";
        Console.Write(Fit($"  PAIRING CODE  {code[..3]} {code[3..]}   valid {secondsLeft,2}s   ·   join: http://{ip}{url}   ·   www.ionity.co.za"));
        Console.ResetColor();
    }
}
