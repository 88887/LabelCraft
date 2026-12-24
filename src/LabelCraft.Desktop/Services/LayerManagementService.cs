using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    public enum DeleteLayerObjectsStrategy
    {
        DeleteObjects = 0,
        MoveToTargetLayer = 1
    }

    /// <summary>
    /// REQ-DES-12 / ADR-0009: Pure domain service for designer layer operations
    /// (add, duplicate, rename, delete with object handling, reorder, visibility/lock toggle, move elements across layers).
    /// All mutating methods operate directly on LabelTemplate so callers can wrap them in a single UndoRedoManager snapshot.
    /// </summary>
    public static class LayerManagementService
    {
        /// <summary>
        /// Ensures template.Layers is explicitly initialized when a user performs a layer mutation.
        /// Existing elements with null LayerId are bound to the initial layer only when needed.
        /// </summary>
        public static List<LabelLayer> EnsureExplicitLayers(LabelTemplate template)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            if (template.Layers == null || template.Layers.Count == 0)
            {
                var defaultLayer = LabelLayer.CreateImplicitDefault();
                template.Layers = new List<LabelLayer> { defaultLayer };
            }

            return template.Layers;
        }

        public static string GenerateNextLayerName(LabelTemplate template, string basePrefix = "层")
        {
            var effectivePrefix = string.Equals(basePrefix, "层", StringComparison.Ordinal)
                ? LocalizationService.TranslateRuntimeText("层")
                : basePrefix;
            var layers = TemplateLayerResolver.GetEffectiveLayers(template);
            var existing = new HashSet<string>(
                layers.Where(l => !string.IsNullOrWhiteSpace(l.Name)).Select(l => l.Name.Trim()),
                StringComparer.OrdinalIgnoreCase);

            int idx = 1;
            while (existing.Contains($"{effectivePrefix} {idx}") || existing.Contains($"{basePrefix} {idx}"))
            {
                idx++;
            }
            return $"{effectivePrefix} {idx}";
        }

        public static LabelLayer AddLayer(LabelTemplate template, string? name = null, int? insertIndex = null)
        {
            var layers = EnsureExplicitLayers(template);
            var layer = new LabelLayer
            {
                Id = "layer_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Name = string.IsNullOrWhiteSpace(name) ? GenerateNextLayerName(template) : name!.Trim(),
                IsVisible = true,
                IsLocked = false,
                PrintMode = LayerPrintMode.Always,
                DesignOpacity = LabelLayer.DefaultDesignOpacity
            };

            if (insertIndex.HasValue && insertIndex.Value >= 0 && insertIndex.Value <= layers.Count)
            {
                layers.Insert(insertIndex.Value, layer);
            }
            else
            {
                // Add on top (highest index)
                layers.Add(layer);
            }

            return layer;
        }

        public static LabelLayer DuplicateLayer(LabelTemplate template, string sourceLayerId)
        {
            var layers = EnsureExplicitLayers(template);
            var sourceIndex = layers.FindIndex(l => string.Equals(l.Id, sourceLayerId, StringComparison.Ordinal));
            if (sourceIndex < 0)
            {
                sourceIndex = 0;
            }

            var source = layers[sourceIndex];
            var clone = source.Clone();
            clone.Id = "layer_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            clone.Name = GenerateCopyLayerName(template, source.Name);

            // Insert directly above the source layer (higher index)
            layers.Insert(sourceIndex + 1, clone);

            // Duplicate all elements belonging to source layer into the new layer
            var defaultId = layers[0].Id;
            var sourceElements = template.Elements
                .Where(e => e != null && IsElementOnLayer(e, source.Id, defaultId))
                .ToList();

            var usedNames = new HashSet<string>(
                template.Elements.Where(e => e != null && !string.IsNullOrWhiteSpace(e.Name)).Select(e => e.Name!),
                StringComparer.OrdinalIgnoreCase);

            var elementIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var el in sourceElements)
            {
                var elClone = CloneSingleElement(el);
                elClone.Id = Guid.NewGuid().ToString("N");
                elClone.LayerId = clone.Id;
                elClone.Name = GenerateUniqueElementCopyName(el.Name, usedNames);
                usedNames.Add(elClone.Name);
                template.Elements.Add(elClone);
                if (!string.IsNullOrEmpty(el.Id))
                {
                    elementIdMap[el.Id] = elClone.Id;
                }
            }

            if (template.Groups != null && template.Groups.Count > 0 && elementIdMap.Count >= 2)
            {
                var usedGroupNames = new HashSet<string>(
                    template.Groups.Where(g => !string.IsNullOrWhiteSpace(g?.Name)).Select(g => g!.Name.Trim()),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var group in template.Groups.ToList())
                {
                    if (group?.MemberElementIds == null || group.MemberElementIds.Count < 2)
                    {
                        continue;
                    }

                    if (!group.MemberElementIds.All(id => !string.IsNullOrEmpty(id) && elementIdMap.ContainsKey(id)))
                    {
                        continue;
                    }

                    var mappedMemberIds = group.MemberElementIds
                        .Select(id => elementIdMap[id])
                        .Distinct(StringComparer.Ordinal)
                        .ToList();
                    if (mappedMemberIds.Count < 2)
                    {
                        continue;
                    }

                    var newGroupName = GenerateUniqueElementCopyName(
                        string.IsNullOrWhiteSpace(group.Name) ? "编组" : group.Name,
                        usedGroupNames);
                    usedGroupNames.Add(newGroupName);

                    template.Groups.Add(new ElementGroup
                    {
                        Id = "grp_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                        Name = newGroupName,
                        MemberElementIds = mappedMemberIds
                    });
                }
            }

            return clone;
        }

        public static bool CanDeleteLayer(LabelTemplate template)
        {
            var layers = TemplateLayerResolver.GetEffectiveLayers(template);
            return layers.Count > 1;
        }

        public static int CountElementsOnLayer(LabelTemplate template, string layerId)
        {
            if (template?.Elements == null) return 0;
            var layers = TemplateLayerResolver.GetEffectiveLayers(template);
            var defaultId = layers.Count > 0 ? layers[0].Id : LabelLayer.DefaultLayerId;
            return template.Elements.Count(e => e != null && IsElementOnLayer(e, layerId, defaultId));
        }

        public static bool DeleteLayer(
            LabelTemplate template,
            string layerId,
            DeleteLayerObjectsStrategy strategy,
            string? targetLayerId = null)
        {
            if (!CanDeleteLayer(template))
            {
                return false;
            }

            var layers = EnsureExplicitLayers(template);
            var index = layers.FindIndex(l => string.Equals(l.Id, layerId, StringComparison.Ordinal));
            if (index < 0)
            {
                return false;
            }

            var defaultId = layers[0].Id;

            if (strategy == DeleteLayerObjectsStrategy.DeleteObjects)
            {
                template.Elements.RemoveAll(e => e != null && IsElementOnLayer(e, layerId, defaultId));
                ElementGroupService.CleanupGroupsAfterElementChanges(template);
            }
            else
            {
                string? destinationId = targetLayerId;
                if (string.IsNullOrWhiteSpace(destinationId) ||
                    string.Equals(destinationId, layerId, StringComparison.Ordinal) ||
                    !layers.Any(l => string.Equals(l.Id, destinationId, StringComparison.Ordinal)))
                {
                    destinationId = layers[index > 0 ? index - 1 : 1].Id;
                }

                foreach (var el in template.Elements)
                {
                    if (el != null && IsElementOnLayer(el, layerId, defaultId))
                    {
                        el.LayerId = destinationId;
                    }
                }
            }

            layers.RemoveAt(index);

            // If removed layer was index 0, ensure any remaining elements with null LayerId remain valid
            // (they naturally map to new layers[0]).
            return true;
        }

        public static bool RenameLayer(LabelTemplate template, string layerId, string newName)
        {
            if (string.IsNullOrWhiteSpace(newName)) return false;
            var layers = EnsureExplicitLayers(template);
            var layer = layers.FirstOrDefault(l => string.Equals(l.Id, layerId, StringComparison.Ordinal));
            if (layer == null) return false;
            layer.Name = newName.Trim();
            return true;
        }

        /// <summary>
        /// Moves a layer UP in visual stacking order (toward topmost = higher index in template.Layers).
        /// </summary>
        public static bool MoveLayerUp(LabelTemplate template, string layerId)
        {
            var layers = EnsureExplicitLayers(template);
            var index = layers.FindIndex(l => string.Equals(l.Id, layerId, StringComparison.Ordinal));
            if (index < 0 || index >= layers.Count - 1) return false;

            EnsureNullLayerIdsBoundToBottom(template, layers[0].Id);
            (layers[index], layers[index + 1]) = (layers[index + 1], layers[index]);
            return true;
        }

        /// <summary>
        /// Moves a layer DOWN in visual stacking order (toward bottommost = lower index in template.Layers).
        /// </summary>
        public static bool MoveLayerDown(LabelTemplate template, string layerId)
        {
            var layers = EnsureExplicitLayers(template);
            var index = layers.FindIndex(l => string.Equals(l.Id, layerId, StringComparison.Ordinal));
            if (index <= 0) return false;

            EnsureNullLayerIdsBoundToBottom(template, layers[0].Id);
            (layers[index], layers[index - 1]) = (layers[index - 1], layers[index]);
            return true;
        }

        /// <summary>
        /// Moves a layer directly to a target model index (0 = bottommost, Count - 1 = topmost).
        /// </summary>
        public static bool MoveLayerToIndex(LabelTemplate template, string layerId, int targetModelIndex)
        {
            var layers = EnsureExplicitLayers(template);
            if (layers.Count <= 1) return false;

            var currentIndex = layers.FindIndex(l => string.Equals(l.Id, layerId, StringComparison.Ordinal));
            if (currentIndex < 0) return false;

            var clampedTarget = Math.Max(0, Math.Min(layers.Count - 1, targetModelIndex));
            if (currentIndex == clampedTarget) return false;

            EnsureNullLayerIdsBoundToBottom(template, layers[0].Id);
            var layer = layers[currentIndex];
            layers.RemoveAt(currentIndex);
            layers.Insert(clampedTarget, layer);
            return true;
        }

        public static bool ToggleVisibility(LabelTemplate template, string layerId)
        {
            var layers = EnsureExplicitLayers(template);
            var layer = layers.FirstOrDefault(l => string.Equals(l.Id, layerId, StringComparison.Ordinal));
            if (layer == null) return false;
            layer.IsVisible = !layer.IsVisible;
            return true;
        }

        public static bool ToggleLock(LabelTemplate template, string layerId)
        {
            var layers = EnsureExplicitLayers(template);
            var layer = layers.FirstOrDefault(l => string.Equals(l.Id, layerId, StringComparison.Ordinal));
            if (layer == null) return false;
            layer.IsLocked = !layer.IsLocked;
            return true;
        }

        public static bool MoveElementsToLayer(LabelTemplate template, IEnumerable<string> elementIds, string targetLayerId)
        {
            if (template == null || elementIds == null || string.IsNullOrWhiteSpace(targetLayerId)) return false;
            var layers = TemplateLayerResolver.GetEffectiveLayers(template);
            var targetLayer = layers.FirstOrDefault(l => string.Equals(l.Id, targetLayerId, StringComparison.Ordinal));
            if (targetLayer == null || targetLayer.IsLocked)
            {
                return false;
            }

            var layerById = layers.ToDictionary(l => l.Id, StringComparer.Ordinal);
            var bottomLayerId = layers[0].Id;
            var idSet = new HashSet<string>(elementIds, StringComparer.Ordinal);

            var movableElements = new List<LabelElement>();
            foreach (var el in template.Elements)
            {
                if (el == null || !idSet.Contains(el.Id)) continue;
                var effectiveSourceLayerId = string.IsNullOrEmpty(el.LayerId) ? bottomLayerId : el.LayerId!;
                if (layerById.TryGetValue(effectiveSourceLayerId, out var sourceLayer) && sourceLayer.IsLocked)
                {
                    continue;
                }
                if (!string.Equals(effectiveSourceLayerId, targetLayerId, StringComparison.Ordinal))
                {
                    movableElements.Add(el);
                }
            }

            if (movableElements.Count == 0)
            {
                return false;
            }

            EnsureExplicitLayers(template);
            foreach (var el in movableElements)
            {
                el.LayerId = targetLayerId;
            }
            return true;
        }

        public static bool IsElementOnLayer(LabelElement element, string layerId, string bottommostLayerId)
        {
            if (string.IsNullOrEmpty(element.LayerId))
            {
                return string.Equals(layerId, bottommostLayerId, StringComparison.Ordinal);
            }
            return string.Equals(element.LayerId, layerId, StringComparison.Ordinal);
        }

        private static void EnsureNullLayerIdsBoundToBottom(LabelTemplate template, string currentBottomLayerId)
        {
            foreach (var el in template.Elements)
            {
                if (el != null && string.IsNullOrEmpty(el.LayerId))
                {
                    el.LayerId = currentBottomLayerId;
                }
            }
        }

        private static string GenerateCopyLayerName(LabelTemplate template, string sourceName)
        {
            var layers = TemplateLayerResolver.GetEffectiveLayers(template);
            var existing = new HashSet<string>(
                layers.Where(l => !string.IsNullOrWhiteSpace(l.Name)).Select(l => l.Name.Trim()),
                StringComparer.OrdinalIgnoreCase);

            var candidate = $"{sourceName} 副本";
            if (!existing.Contains(candidate)) return candidate;
            int idx = 2;
            while (existing.Contains($"{sourceName} 副本 {idx}"))
            {
                idx++;
            }
            return $"{sourceName} 副本 {idx}";
        }

        private static LabelElement CloneSingleElement(LabelElement source)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(source, TemplateEditingHelper.ModelJsonOptions);
            return System.Text.Json.JsonSerializer.Deserialize<LabelElement>(json, TemplateEditingHelper.ModelJsonOptions)
                ?? throw new InvalidOperationException("Failed to clone element.");
        }

        private static string GenerateUniqueElementCopyName(string? sourceName, HashSet<string> usedNames)
        {
            var baseName = string.IsNullOrWhiteSpace(sourceName) ? "对象" : sourceName!.Trim();
            var candidate = $"{baseName} 副本";
            if (!usedNames.Contains(candidate)) return candidate;
            int idx = 2;
            while (usedNames.Contains($"{baseName} 副本 {idx}"))
            {
                idx++;
            }
            return $"{baseName} 副本 {idx}";
        }
    }
}
