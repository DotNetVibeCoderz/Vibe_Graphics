// blitz — the Blitz.Net command-line tool.
// Made by Gravicode Studios, led by Kang Fadhil.
//
// Hand-rolled argument parsing keeps the tool dependency-free and Native AOT friendly.

using System.Diagnostics;
using System.Reflection;
using Blitz.Net.Cli;

Console.OutputEncoding = System.Text.Encoding.UTF8;
return await Cli.RunAsync(args);

namespace Blitz.Net.Cli
{
    internal static class Cli
    {
        private static readonly string Version =
            typeof(Cli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

        public static async Task<int> RunAsync(string[] args)
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                PrintHelp();
                return 0;
            }

            var rest = args[1..];
            try
            {
                return args[0] switch
                {
                    "new" => New(rest),
                    "templates" => Templates(rest),
                    "run" => Run(rest),
                    "build" or "publish" => Build(rest),
                    "atlas" => Atlas.Execute(rest),
                    "assets" => Assets.Execute(rest),
                    "doctor" => Doctor.Execute(),
                    "ai" => await AiCommand.ExecuteAsync(rest),
                    "mod" => await ModCommand.ExecuteAsync(rest),
                    "info" or "--version" or "-v" => Info(),
                    _ => Unknown(args[0]),
                };
            }
            catch (CliException ex)
            {
                Out.Error(ex.Message);
                return 1;
            }
        }

        private static void PrintHelp()
        {
            Out.Banner(Version);
            Console.WriteLine("""
                Usage: blitz <command> [options]

                Commands:
                  new <kind> <Name> [-o <dir>]     Create a project. Kinds: desktop, web, ecs, server, mobile
                  templates install                Install the Blitz.Net project templates (dotnet new)
                  run [project]                    Build and run a game (Debug)
                  build [project] [--aot] [--web] [-r <rid>] [-o <dir>]
                                                   Publish a Release build. --aot makes a Native AOT binary,
                                                   --web publishes a Blazor WebAssembly game
                  atlas pack <dir> -o <atlas.png> [--padding <n>] [--max <size>]
                                                   Pack every PNG in a folder into one atlas + JSON
                  atlas grid <sheet.png> <cellW> <cellH> [-o <atlas.json>] [--prefix <name>]
                                                   Slice a sprite sheet into named regions
                  assets <build|clean|watch> [content.json] [-o <dir>] [--force]
                                                   Run the content pipeline: atlases, BC7 textures, audio
                  doctor                           Check .NET, workloads, Rust and templates
                  ai <prompt> [--provider <p>]     Ask the Blitz.Net AI assistant (needs an API key)
                  ai image "<desc>" [--kind sprite|icon|tile|tileset|edges16|sheet] [-o <dir>]
                                                   Generate game art (offline procedural without an image provider)
                  mod <new|validate|pack|keygen|publish> ...
                                                   Create, check, package, sign and upload mods
                                                   (.blitzmod; Steam Workshop and mod.io)
                  info                             Show the version and credits

                Examples:
                  blitz new desktop SpaceRocks
                  blitz build --aot -r win-x64
                  blitz atlas pack art/characters -o Content/characters.png
                """);
        }

        private static int Unknown(string command)
        {
            Out.Error($"Unknown command '{command}'. Run 'blitz --help' to see the commands.");
            return 1;
        }

        private static int Info()
        {
            Out.Banner(Version);
            Console.WriteLine($"  Runtime   .NET {Environment.Version}");
            Console.WriteLine($"  OS        {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
            Console.WriteLine($"  Engine    Blitz.Net {typeof(Blitz.Net.Game).Assembly.GetName().Version}");
            return 0;
        }

        // ------------------------------------------------------------------ new / templates

        private static readonly Dictionary<string, string> TemplateNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["desktop"] = "blitz-desktop",
            ["web"] = "blitz-web",
            ["ecs"] = "blitz-ecs",
            ["server"] = "blitz-server",
            ["mobile"] = "blitz-mobile",
        };

        private static int New(string[] args)
        {
            if (args.Length < 2)
                throw new CliException("Usage: blitz new <desktop|web|ecs|server> <Name> [-o <dir>]");
            if (!TemplateNames.TryGetValue(args[0], out var template))
                throw new CliException($"Unknown project kind '{args[0]}'. Pick one of: {string.Join(", ", TemplateNames.Keys)}.");

            string name = args[1];
            string output = Opt(args, "-o") ?? name;
            int code = Proc.Run("dotnet", $"new {template} -n \"{name}\" -o \"{output}\"");
            if (code != 0)
            {
                Out.Hint("If the template was not found, install it first: blitz templates install");
                return code;
            }
            Out.Ok($"Created {name} in {Path.GetFullPath(output)}");
            Out.Hint($"Next: cd {output} && blitz run");
            return 0;
        }

        private static int Templates(string[] args)
        {
            if (args.Length == 0 || args[0] != "install")
                throw new CliException("Usage: blitz templates install");
            return Proc.Run("dotnet", "new install Blitz.Net.Templates");
        }

        // ------------------------------------------------------------------ run / build

        private static int Run(string[] args)
        {
            string project = args.Length > 0 && !args[0].StartsWith('-') ? $"--project \"{args[0]}\"" : "";
            return Proc.Run("dotnet", $"run {project}".Trim());
        }

        private static int Build(string[] args)
        {
            string? project = args.Length > 0 && !args[0].StartsWith('-') ? args[0] : null;
            bool aot = Has(args, "--aot");
            bool web = Has(args, "--web");
            string? rid = Opt(args, "-r");
            string output = Opt(args, "-o") ?? Path.Combine("dist", web ? "web" : rid ?? "app");

            if (aot && web)
                throw new CliException("--aot and --web cannot be combined. For a WebAssembly AOT build use --web with -p:RunAOTCompilation=true in the project.");

            var cmd = $"publish {(project is null ? "" : $"\"{project}\" ")}-c Release -o \"{output}\"";
            if (aot)
            {
                rid ??= System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
                cmd += $" -r {rid} -p:PublishAot=true";
            }
            else if (rid is not null)
            {
                cmd += $" -r {rid} --self-contained";
            }

            var sw = Stopwatch.StartNew();
            int code = Proc.Run("dotnet", cmd);
            if (code == 0)
                Out.Ok($"Published to {Path.GetFullPath(output)} in {sw.Elapsed.TotalSeconds:0.0}s");
            return code;
        }

        // ------------------------------------------------------------------ helpers

        internal static bool Has(string[] args, string flag) => Array.IndexOf(args, flag) >= 0;

        internal static string? Opt(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        internal static int IntOpt(string[] args, string name, int fallback)
        {
            var v = Opt(args, name);
            if (v is null) return fallback;
            return int.TryParse(v, out int n) && n >= 0 ? n : throw new CliException($"{name} expects a whole number, got '{v}'.");
        }
    }

    internal sealed class CliException(string message) : Exception(message);

    internal static class Proc
    {
        public static int Run(string file, string arguments)
        {
            Out.Step($"{file} {arguments}");
            using var p = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false })
                ?? throw new CliException($"Could not start '{file}'.");
            p.WaitForExit();
            return p.ExitCode;
        }

        /// <summary>Runs a command and captures its first output line; null when the tool is missing.</summary>
        public static string? Capture(string file, string arguments)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(file, arguments)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                if (p is null) return null;
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode == 0 ? output.Trim() : null;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }
    }

    internal static class Out
    {
        public static void Banner(string version)
        {
            Write(ConsoleColor.Yellow, "  ⚡ BLITZ.NET");
            Console.WriteLine($"  v{version}");
            Write(ConsoleColor.DarkGray, "  Modern 2D Game Engine for .NET, Supercharged by Rust\n");
            Write(ConsoleColor.DarkGray, "  Made by Gravicode Studios, led by Kang Fadhil · Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil\n\n");
        }

        public static void Step(string text) => Write(ConsoleColor.DarkCyan, $"› {text}\n");
        public static void Ok(string text) => Write(ConsoleColor.Green, $"✓ {text}\n");
        public static void Warn(string text) => Write(ConsoleColor.Yellow, $"! {text}\n");
        public static void Hint(string text) => Write(ConsoleColor.DarkGray, $"  {text}\n");
        public static void Error(string text) => Write(ConsoleColor.Red, $"✗ {text}\n", Console.Error);

        private static void Write(ConsoleColor color, string text, TextWriter? writer = null)
        {
            var old = Console.ForegroundColor;
            Console.ForegroundColor = color;
            (writer ?? Console.Out).Write(text);
            Console.ForegroundColor = old;
        }
    }
}
