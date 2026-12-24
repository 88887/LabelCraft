using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LabelCraft.Ai.Models;
using LabelCraft.Ai.Security;

namespace LabelCraft.Ai.Storage
{
    public sealed class AiPersistedMessageRecord
    {
        public string Role { get; set; } = "user";
        public string Text { get; set; } = string.Empty;
        public List<string> AttachmentBadges { get; set; } = new List<string>();
        public string? SummaryBadge { get; set; }
        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class AiPersistedSessionRecord
    {
        public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "新对话";
        public string TemplateId { get; set; } = string.Empty;
        public string TemplateName { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public List<AiPersistedMessageRecord> Messages { get; set; } = new List<AiPersistedMessageRecord>();
    }

    /// <summary>
    /// Stores sanitized AI conversation history locally under %LocalAppData%\LabelCraft\ai-sessions\
    /// without touching .albl template files or persisting any API keys or raw binary attachments.
    /// </summary>
    public sealed class AiChatHistoryStore
    {
        public const int MaxStoredSessions = 50;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        private readonly string _storeFilePath;
        private readonly object _sync = new object();

        public AiChatHistoryStore(string? baseDirectory = null)
        {
            var root = string.IsNullOrWhiteSpace(baseDirectory)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LabelCraft", "ai-sessions")
                : baseDirectory!;
            _storeFilePath = Path.Combine(root, "sessions.json");
        }

        public List<AiPersistedSessionRecord> LoadAll()
        {
            lock (_sync)
            {
                return LoadAllUnsafe();
            }
        }

        public void UpsertSession(AiPersistedSessionRecord record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.SessionId))
            {
                return;
            }

            lock (_sync)
            {
                var list = LoadAllUnsafe();
                list.RemoveAll(s => string.Equals(s.SessionId, record.SessionId, StringComparison.OrdinalIgnoreCase));

                var sanitized = new AiPersistedSessionRecord
                {
                    SessionId = record.SessionId,
                    Title = AiDiagnosticSanitizer.SanitizeText(record.Title, "新对话", maxLength: 60),
                    TemplateId = record.TemplateId ?? string.Empty,
                    TemplateName = AiDiagnosticSanitizer.SanitizeText(record.TemplateName, "未命名模板", maxLength: 80),
                    CreatedAtUtc = record.CreatedAtUtc,
                    UpdatedAtUtc = DateTime.UtcNow,
                    Messages = (record.Messages ?? new List<AiPersistedMessageRecord>())
                        .TakeLast(40)
                        .Select(m => new AiPersistedMessageRecord
                        {
                            Role = m.Role == "assistant" ? "assistant" : "user",
                            Text = AiDiagnosticSanitizer.SanitizeText(m.Text, string.Empty, maxLength: 4000),
                            AttachmentBadges = (m.AttachmentBadges ?? new List<string>())
                                .Take(10)
                                .Select(b => AiDiagnosticSanitizer.SanitizeText(b, string.Empty, maxLength: 120))
                                .Where(b => !string.IsNullOrWhiteSpace(b))
                                .ToList(),
                            SummaryBadge = string.IsNullOrWhiteSpace(m.SummaryBadge)
                                ? null
                                : AiDiagnosticSanitizer.SanitizeText(m.SummaryBadge, string.Empty, maxLength: 160),
                            TimestampUtc = m.TimestampUtc
                        })
                        .ToList()
                };

                list.Insert(0, sanitized);
                if (list.Count > MaxStoredSessions)
                {
                    list = list.OrderByDescending(s => s.UpdatedAtUtc).Take(MaxStoredSessions).ToList();
                }

                SaveAllUnsafe(list);
            }
        }

        public void DeleteSession(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return;
            lock (_sync)
            {
                var list = LoadAllUnsafe();
                var removed = list.RemoveAll(s => string.Equals(s.SessionId, sessionId, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    SaveAllUnsafe(list);
                }
            }
        }

        private List<AiPersistedSessionRecord> LoadAllUnsafe()
        {
            try
            {
                if (!File.Exists(_storeFilePath))
                {
                    return new List<AiPersistedSessionRecord>();
                }

                var json = File.ReadAllText(_storeFilePath, Encoding.UTF8);
                var items = JsonSerializer.Deserialize<List<AiPersistedSessionRecord>>(json, JsonOptions);
                return items?
                    .Where(s => s != null && !string.IsNullOrWhiteSpace(s.SessionId))
                    .OrderByDescending(s => s.UpdatedAtUtc)
                    .ToList() ?? new List<AiPersistedSessionRecord>();
            }
            catch
            {
                return new List<AiPersistedSessionRecord>();
            }
        }

        private void SaveAllUnsafe(List<AiPersistedSessionRecord> list)
        {
            try
            {
                var dir = Path.GetDirectoryName(_storeFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var tempPath = _storeFilePath + ".tmp";
                var json = JsonSerializer.Serialize(list, JsonOptions);
                File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                File.Move(tempPath, _storeFilePath, overwrite: true);
            }
            catch
            {
                // Best-effort history persistence; never interrupt label design.
            }
        }
    }
}
