using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AutoLabel.Core.Diagnostics;
using AutoLabel.Mcp.Protocol;
using AutoLabel.Mcp.Security;
using AutoLabel.Mcp.Services;

namespace AutoLabel.Mcp
{
    public static class Program
    {
        public const string WorkspaceRootEnvVar = "AUTOLABEL_MCP_ROOT";

        public static async Task<int> Main(string[] args)
        {
            // Capture raw stdio streams BEFORE redirecting Console.Out so no library can pollute stdout.
            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var stdinStream = Console.OpenStandardInput();
            using var stdoutStream = Console.OpenStandardOutput();
            using var reader = new StreamReader(stdinStream, utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 8192, leaveOpen: true);
            using var writer = new StreamWriter(stdoutStream, utf8NoBom, bufferSize: 8192, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n"
            };

            Console.SetOut(TextWriter.Null);

            var logger = new FileDiagnosticLogger();
            try
            {
                var workspaceRoot = ResolveWorkspaceRoot(args, Environment.GetEnvironmentVariable(WorkspaceRootEnvVar));
                var pathGuard = new WorkspacePathGuard(workspaceRoot);
                var dispatcher = new McpLabelToolDispatcher(pathGuard, logger: logger);
                var server = new McpStdioServer(dispatcher, logger);

                logger.LogInfo("McpServer", $"AutoLabel.Mcp started (workspaceConfigured={pathGuard.IsConfigured}).");

                using var cts = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) =>
                {
                    e.Cancel = true;
                    cts.Cancel();
                };

                await server.RunAsync(reader, writer, cts.Token).ConfigureAwait(false);
                logger.LogInfo("McpServer", "AutoLabel.Mcp stopped cleanly.");
                return 0;
            }
            catch (Exception ex)
            {
                logger.LogError("McpServer", "INTERNAL_ERROR", "Fatal error in AutoLabel.Mcp host.", ex);
                return 1;
            }
        }

        internal static string? ResolveWorkspaceRoot(string[]? args, string? envValue)
        {
            if (args != null)
            {
                for (var i = 0; i < args.Length; i++)
                {
                    var arg = args[i];
                    if (string.Equals(arg, "--workspace-root", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 < args.Length)
                        {
                            return args[i + 1];
                        }
                        return string.Empty;
                    }

                    const string prefix = "--workspace-root=";
                    if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return arg.Substring(prefix.Length);
                    }
                }
            }

            return envValue;
        }
    }
}
