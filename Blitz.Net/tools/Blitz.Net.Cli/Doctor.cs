namespace Blitz.Net.Cli;

/// <summary><c>blitz doctor</c>: checks the toolchain a Blitz.Net project needs and says how to fix gaps.</summary>
internal static class Doctor
{
    public static int Execute()
    {
        int problems = 0;

        var sdk = Proc.Capture("dotnet", "--version");
        if (sdk is null) { Out.Error(".NET SDK not found. Install .NET 10: https://dot.net/download"); problems++; }
        else if (!int.TryParse(sdk.Split('.')[0], out int major) || major < 10) { Out.Error($".NET SDK {sdk} is too old. Blitz.Net needs .NET 10 or newer."); problems++; }
        else Out.Ok($".NET SDK {sdk}");

        var workloads = Proc.Capture("dotnet", "workload list") ?? "";
        if (workloads.Contains("wasm-tools", StringComparison.OrdinalIgnoreCase)) Out.Ok("wasm-tools workload (WebAssembly AOT and SIMD)");
        else Out.Warn("wasm-tools workload missing. Web games still run; for WebAssembly AOT run: dotnet workload install wasm-tools");

        var templates = Proc.Capture("dotnet", "new list blitz") ?? "";
        if (templates.Contains("blitz-desktop", StringComparison.OrdinalIgnoreCase)) Out.Ok("Blitz.Net project templates");
        else Out.Warn("Project templates not installed. Run: blitz templates install");

        var cargo = Proc.Capture("cargo", "--version");
        if (cargo is null) Out.Warn("Rust (cargo) not found. Optional: only needed to rebuild the native module. https://rustup.rs");
        else Out.Ok(cargo);

        bool aotToolchain = OperatingSystem.IsWindows()
            ? Directory.Exists(@"C:\Program Files\Microsoft Visual Studio") || Directory.Exists(@"C:\Program Files (x86)\Microsoft Visual Studio")
            : Proc.Capture("clang", "--version") is not null || Proc.Capture("gcc", "--version") is not null;
        if (aotToolchain) Out.Ok("Native toolchain for Native AOT");
        else Out.Warn("No native linker found. Native AOT publishing needs the C++ build tools (Windows) or clang (Linux/macOS).");

        bool llm = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BLITZ_LLM_PROVIDER"));
        if (llm) Out.Ok($"AI provider: {Environment.GetEnvironmentVariable("BLITZ_LLM_PROVIDER")}");
        else Out.Hint("AI provider not set (optional). Set BLITZ_LLM_PROVIDER and BLITZ_LLM_API_KEY to use 'blitz ai'.");

        Console.WriteLine();
        if (problems == 0) Out.Ok("Ready to make games.");
        else Out.Error($"{problems} problem(s) need fixing before you can build.");
        return problems == 0 ? 0 : 1;
    }
}
