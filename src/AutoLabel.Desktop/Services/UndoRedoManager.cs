using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoLabel.Core.Models;

namespace AutoLabel.Desktop.Services
{
    public sealed class UndoRedoManager
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly Stack<string> _undoStack = new Stack<string>();
        private readonly Stack<string> _redoStack = new Stack<string>();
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
            PushCapturedSnapshot(CaptureSnapshot(current));
        }

        public void PushCapturedSnapshot(string snapshotJson)
        {
            if (string.IsNullOrEmpty(snapshotJson)) return;
            _undoStack.Push(snapshotJson);
            _redoStack.Clear();
            while (_undoStack.Count > _maxDepth)
            {
                // Trim oldest if needed (rare for interactive sessions)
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
            if (!CanUndo) return null;
            _redoStack.Push(JsonSerializer.Serialize(current, JsonOptions));
            var prevJson = _undoStack.Pop();
            return JsonSerializer.Deserialize<LabelTemplate>(prevJson, JsonOptions);
        }

        public LabelTemplate? Redo(LabelTemplate current)
        {
            if (!CanRedo) return null;
            _undoStack.Push(JsonSerializer.Serialize(current, JsonOptions));
            var nextJson = _redoStack.Pop();
            return JsonSerializer.Deserialize<LabelTemplate>(nextJson, JsonOptions);
        }

        public void Clear()
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }
    }
}
