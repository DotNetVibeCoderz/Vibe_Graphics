using System.Text;
using Blitz.Net.AI.Llm;

namespace Blitz.Net.Cli;

/// <summary>
/// <c>blitz ai "&lt;request&gt;" [-o File.cs] [--provider p] [--model m]</c>: streams engine-aware C# from the
/// AI code assistant. The connection comes from BLITZ_LLM_* environment variables; flags override them.
/// Without a configured provider it prints the offline starter template, so the command never dead-ends.
/// </summary>
internal static class AiCommand
{
    public static async Task<int> ExecuteAsync(string[] args)
    {
        string? request = args.FirstOrDefault(a => !a.StartsWith('-') && !IsOptionValue(args, a));
        if (string.IsNullOrWhiteSpace(request))
            throw new CliException("Usage: blitz ai \"<what to build>\" [-o <File.cs>] [--provider anthropic|azure|openai|deepseek] [--model <name>]");

        string? provider = Cli.Opt(args, "--provider") ?? Environment.GetEnvironmentVariable(LlmClientFactory.ProviderVariable);
        var client = LlmClientFactory.Create(
            provider,
            Cli.Opt(args, "--endpoint") ?? Environment.GetEnvironmentVariable(LlmClientFactory.EndpointVariable),
            Environment.GetEnvironmentVariable(LlmClientFactory.ApiKeyVariable),
            Cli.Opt(args, "--model") ?? Environment.GetEnvironmentVariable(LlmClientFactory.ModelVariable),
            workspaceId: Environment.GetEnvironmentVariable(LlmClientFactory.WorkspaceVariable));

        if (client is null)
        {
            Out.Warn("No AI provider is configured, so this is the offline starter template.");
            Out.Hint($"Set {LlmClientFactory.ProviderVariable} (anthropic, azure, openai or deepseek), {LlmClientFactory.ApiKeyVariable} and, if needed, {LlmClientFactory.ModelVariable} / {LlmClientFactory.EndpointVariable}.");
        }
        else
        {
            Out.Step($"Asking {provider} …");
        }

        var assistant = new AiCodeAssistant(client);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var raw = new StringBuilder();
        try
        {
            await foreach (var chunk in assistant.StreamAsync(request, cts.Token))
            {
                raw.Append(chunk);
                Console.Write(chunk);
            }
        }
        catch (OperationCanceledException)
        {
            Out.Warn("\nStopped.");
            return 130;
        }
        catch (HttpRequestException ex)
        {
            throw new CliException($"The AI provider could not be reached: {ex.Message}");
        }
        Console.WriteLine();

        string? output = Cli.Opt(args, "-o");
        if (output is not null)
        {
            var result = AiCodeAssistant.Parse(raw.ToString());
            File.WriteAllText(output, result.Code);
            Out.Ok($"Saved the code to {Path.GetFullPath(output)}");
        }
        return 0;
    }

    private static bool IsOptionValue(string[] args, string value)
    {
        int i = Array.IndexOf(args, value);
        return i > 0 && args[i - 1].StartsWith('-');
    }
}
