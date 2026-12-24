using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Diagnostics;

namespace LabelCraft.Mcp.Protocol
{
    public interface IMcpToolDispatcher
    {
        IReadOnlyList<McpToolDefinition> ListTools();
        bool HasTool(string name);
        Task<McpToolCallResult> CallToolAsync(string name, JsonElement? arguments, CancellationToken ct);
    }

    /// <summary>
    /// Line-delimited UTF-8 (no BOM) stdio JSON-RPC 2.0 server for MCP (REQ-MCP-01).
    /// Writes ONLY JSON-RPC response lines to output; never writes logs to stdout.
    /// </summary>
    public sealed class McpStdioServer
    {
        public static readonly IReadOnlyList<string> SupportedProtocolVersions = McpJsonRpcProcessor.SupportedProtocolVersions;
        public const string LatestProtocolVersion = McpJsonRpcProcessor.LatestProtocolVersion;
        public const string DefaultProtocolVersion = McpJsonRpcProcessor.DefaultProtocolVersion;

        private readonly McpJsonRpcProcessor _processor;

        public McpStdioServer(IMcpToolDispatcher dispatcher, IDiagnosticLogger? logger = null)
        {
            if (dispatcher == null) throw new ArgumentNullException(nameof(dispatcher));
            _processor = new McpJsonRpcProcessor(dispatcher, logger, logCategory: "McpStdio");
        }

        public async Task RunAsync(TextReader input, TextWriter output, CancellationToken ct = default)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (output == null) throw new ArgumentNullException(nameof(output));

            while (!ct.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await input.ReadLineAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (line == null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var responseJson = await ProcessLineAsync(line, ct).ConfigureAwait(false);
                if (responseJson != null)
                {
                    await output.WriteLineAsync(responseJson.AsMemory(), ct).ConfigureAwait(false);
                    await output.FlushAsync(ct).ConfigureAwait(false);
                }
            }
        }

        public async Task<string?> ProcessLineAsync(string line, CancellationToken ct = default)
        {
            var result = await _processor.ProcessMessageAsync(line, allowBatch: false, ct).ConfigureAwait(false);
            return result.ResponseJson;
        }
    }
}
