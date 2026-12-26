// Copyright © Erickson Lopez. MIT License.
using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using EricksonLopez.RateLimiting.Showcase.Levels;

namespace EricksonLopez.RateLimiting.Showcase;

public static class Program
{
    private static readonly ILevel[] _levels =
    [
        new Level00_Conceptual(),
        new Level01_QuickStart(),
        new Level02_Configuration(),
        new Level03_RealWorldUseCases(),
        new Level04_AdvancedIntegration(),
        new Level05_Processing(),
        new Level06_ErrorHandling(),
        new Level07_Scalability(),
        new Level08_Customization(),
        new Level09_Extensions(),
        new Level10_EnterpriseArchitecture(),
        new Level11_ComprehensiveApiCoverage()
    ];

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var runAll = args.Length > 0 && (args[0] == "--all" || args[0] == "-a");

        if (runAll || Console.IsInputRedirected)
        {
            return await RunAllLevelsAsync();
        }

        while (true)
        {
            PrintHeader();
            Console.WriteLine(" Select a pedagogical level to execute:");
            Console.WriteLine(" ─────────────────────────────────────────────────────────────────────────────");
            foreach (var level in _levels)
            {
                Console.WriteLine($" [{level.LevelNumber,2}] Level {level.LevelNumber:D2} — {level.Title}");
            }
            Console.WriteLine(" [ A] Run ALL levels sequentially");
            Console.WriteLine(" [ Q] Quit");
            Console.WriteLine(" ─────────────────────────────────────────────────────────────────────────────");
            Console.Write(" Enter an option: ");

            var input = Console.ReadLine()?.Trim().ToUpperInvariant();
            if (input is null or "Q")
            {
                break;
            }

            try
            {
                if (input == "A")
                {
                    await RunAllLevelsAsync();
                }
                else if (int.TryParse(input, out var selected) && selected >= 0 && selected < _levels.Length)
                {
                    await _levels[selected].RunAsync();
                }
                else
                {
                    Console.WriteLine("Invalid option. Please try again.");
                }
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.Error.WriteLine($"\n[ERROR]: {ex.Message}");
                Console.ResetColor();
            }
        }

        return 0;
    }

    private static async Task<int> RunAllLevelsAsync()
    {
        PrintHeader();
        Console.WriteLine(" >> RUNNING FULL RATE LIMITING SHOWCASE (LEVELS 00 THROUGH 11) <<\n");
        var sw = Stopwatch.StartNew();

        try
        {
            foreach (var level in _levels)
            {
                await level.RunAsync();
            }

            sw.Stop();
            Console.WriteLine("\n================================================================================");
            Console.WriteLine($" [✓] RATE LIMITING SHOWCASE COMPLETED in {sw.ElapsedMilliseconds} ms");
            Console.WriteLine("================================================================================\n");
            return 0;
        }
        catch (Exception ex)
        {
            sw.Stop();
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.WriteLine($"\n[FATAL ERROR]: Showcase failed after {sw.ElapsedMilliseconds} ms: {ex}");
            Console.ResetColor();
            return 1;
        }
    }

    private static void PrintHeader()
    {
        try
        {
            if (!Console.IsOutputRedirected)
            {
                Console.Clear();
            }
        }
        catch
        {
            // Ignore when running in non-interactive console
        }

        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.WriteLine(@"╔══════════════════════════════════════════════════════════════════════════════╗");
        Console.WriteLine(@"║                 ERICKSONLOPEZ.RATELIMITING — OFFICIAL SHOWCASE               ║");
        Console.WriteLine(@"║            Executable Reference Implementation & Progressive API Guide       ║");
        Console.WriteLine(@"╚══════════════════════════════════════════════════════════════════════════════╝");
        Console.ResetColor();
    }
}
