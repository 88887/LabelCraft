using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    public sealed class UndoRedoSnapshot
    {
        public LabelTemplate Template { get; set; } = new LabelTemplate();
        public Dictionary<string, byte[]>? Assets { get; set; }
    }

    public sealed class UndoRedoManager
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        };

        private sealed class UndoEntry
        {
            public string TemplateJson { get; set; } = string.Empty;
            public Dictionary<string, byte[]>? Assets { get; set; }
        }

        private readonly Stack<UndoEntry> _undoStack = new Stack<UndoEntry>();
        private readonly Stack<UndoEntry> _redoStack = new Stack<UndoEntry>();
        private readonly int _maxDepth;

        public UndoRedoManager(int maxDepth = 50)
        {
            _maxDepth = maxDepth;
        }

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        public string CaptureSnapshot(LabelTemplate current)
        {
            return JsonSerializer.Serialize(current, JsonOptions);
        }

        public static LabelTemplate CloneTemplate(LabelTemplate current)
        {
            var json = JsonSerializer.Serialize(current, JsonOptions);
            return JsonSerializer.Deserialize<LabelTemplate>(json, JsonOptions) ?? new LabelTemplate();
        }

        public void PushSnapshot(LabelTemplate current)
        {
            PushCapturedSnapshot(CaptureSnapshot(current), assets: null);
        }

        public void PushSnapshot(LabelTemplate current, IReadOnlyDictionary<string, byte[]>? assets)
        {
            PushCapturedSnapshot(CaptureSnapshot(current), assets != null ? TemplateEditingHelper.CloneAssets(assets) : null);
        }

        public void PushCapturedSnapshot(string snapshotJson)
        {
            PushCapturedSnapshot(snapshotJson, assets: null);
        }

        private void PushCapturedSnapshot(string snapshotJson, Dictionary<string, byte[]>? assets)
        {
            if (string.IsNullOrEmpty(snapshotJson)) return;
            _undoStack.Push(new UndoEntry { TemplateJson = snapshotJson, Assets = assets });
            _redoStack.Clear();
            while (_undoStack.Count > _maxDepth)
            {
                var items = _undoStack.ToArray();
                _undoStack.Clear();
                for (var i = items.Length - 2; i >= 0; i--)
                {
                    _undoStack.Push(items[i]);
                }
            }
        }

        public LabelTemplate? Undo(LabelTemplate current)
        {
            return UndoWithAssets(current, currentAssets: null)?.Template;
        }

        public UndoRedoSnapshot? UndoWithAssets(
            LabelTemplate current,
            IReadOnlyDictionary<string, byte[]>? currentAssets)
        {
            if (!CanUndo) return null;
            _redoStack.Push(new UndoEntry
            {
                TemplateJson = JsonSerializer.Serialize(current, JsonOptions),
                Assets = currentAssets != null ? TemplateEditingHelper.CloneAssets(currentAssets) : null
            });
            var prev = _undoStack.Pop();
            var tpl = JsonSerializer.Deserialize<LabelTemplate>(prev.TemplateJson, JsonOptions);
            if (tpl == null) return null;
            return new UndoRedoSnapshot
            {
                Template = tpl,
                Assets = prev.Assets != null ? TemplateEditingHelper.CloneAssets(prev.Assets) : null
            };
        }

        public LabelTemplate? Redo(LabelTemplate current)
        {
            return RedoWithAssets(current, currentAssets: null)?.Template;
        }

        public UndoRedoSnapshot? RedoWithAssets(
            LabelTemplate current,
            IReadOnlyDictionary<string, byte[]>? currentAssets)
        {
            if (!CanRedo) return null;
            _undoStack.Push(new UndoEntry
            {
                TemplateJson = JsonSerializer.Serialize(current, JsonOptions),
                Assets = currentAssets != null ? TemplateEditingHelper.CloneAssets(currentAssets) : null
            });
            var next = _redoStack.Pop();
            var tpl = JsonSerializer.Deserialize<LabelTemplate>(next.TemplateJson, JsonOptions);
            if (tpl == null) return null;
            return new UndoRedoSnapshot
            {
                Template = tpl,
                Assets = next.Assets != null ? TemplateEditingHelper.CloneAssets(next.Assets) : null
            };
        }

        public void Clear()
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }
    }
}
