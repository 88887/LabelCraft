using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace LabelCraft.Core.Models
{
    /// <summary>
    /// REQ-DES-14 (T2.28): 9-point anchor on an element's unrotated layout box.
    /// Default is TopLeft (0) so legacy v1-v12 templates serialize identically and keep exact geometry.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ElementAnchorPoint
    {
        TopLeft = 0,
        TopCenter = 1,
        TopRight = 2,
        MiddleLeft = 3,
        MiddleCenter = 4,
        MiddleRight = 5,
        BottomLeft = 6,
        BottomCenter = 7,
        BottomRight = 8
    }

    /// <summary>
    /// REQ-DES-15 (T2.28): Design-time guide orientation.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum GuideOrientation
    {
        Horizontal = 0,
        Vertical = 1
    }

    /// <summary>
    /// REQ-DES-13 (T2.28): Non-nested, same-layer element group metadata.
    /// Members remain in LabelTemplate.Elements and keep their own ZIndex / layer order.
    /// </summary>
    public sealed class ElementGroup
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "编组 1";
        public List<string> MemberElementIds { get; set; } = new List<string>();

        public ElementGroup Clone() => new ElementGroup
        {
            Id = Id,
            Name = Name,
            MemberElementIds = MemberElementIds != null
                ? new List<string>(MemberElementIds)
                : new List<string>()
        };
    }

    /// <summary>
    /// REQ-DES-15 (T2.28): Design-time canvas guide line (in template mm).
    /// Persisted in template design metadata; never rendered to 1bpp print bitmaps or SDK thumbnails.
    /// </summary>
    public sealed class CanvasGuide
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public GuideOrientation Orientation { get; set; } = GuideOrientation.Horizontal;
        public double PositionMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsLocked { get; set; }

        public CanvasGuide Clone() => new CanvasGuide
        {
            Id = Id,
            Orientation = Orientation,
            PositionMm = PositionMm,
            IsLocked = IsLocked
        };
    }

    /// <summary>
    /// Shared single-source-of-truth geometry helper for T2.28 (REQ-DES-14 / REQ-DES-16):
    /// anchor coordinates, arbitrary rotation normalization, and rotated axis-aligned bounding boxes.
    /// </summary>
    public static class CanvasGeometryHelper
    {
        public const double AngleEpsilon = 1e-6;

        public static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        public static double NormalizeAngleDeg(double angleDeg)
        {
            if (!IsFinite(angleDeg)) return 0.0;
            var mod = angleDeg % 360.0;
            if (mod < 0.0) mod += 360.0;
            if (Math.Abs(mod - 360.0) <= AngleEpsilon || Math.Abs(mod) <= AngleEpsilon) return 0.0;
            if (Math.Abs(mod - 90.0) <= AngleEpsilon) return 90.0;
            if (Math.Abs(mod - 180.0) <= AngleEpsilon) return 180.0;
            if (Math.Abs(mod - 270.0) <= AngleEpsilon) return 270.0;
            return mod;
        }

        public static bool TryGetOrthogonalRotation(double angleDeg, out RotationDegrees orthogonal)
        {
            var norm = NormalizeAngleDeg(angleDeg);
            if (Math.Abs(norm) <= AngleEpsilon)
            {
                orthogonal = RotationDegrees.Deg0;
                return true;
            }
            if (Math.Abs(norm - 90.0) <= AngleEpsilon)
            {
                orthogonal = RotationDegrees.Deg90;
                return true;
            }
            if (Math.Abs(norm - 180.0) <= AngleEpsilon)
            {
                orthogonal = RotationDegrees.Deg180;
                return true;
            }
            if (Math.Abs(norm - 270.0) <= AngleEpsilon)
            {
                orthogonal = RotationDegrees.Deg270;
                return true;
            }
            orthogonal = RotationDegrees.Deg0;
            return false;
        }

        public static double GetEffectiveRotationAngleDeg(LabelElement element)
        {
            if (element == null) return 0.0;
            if (element.RotationAngleDeg.HasValue && IsFinite(element.RotationAngleDeg.Value))
            {
                return NormalizeAngleDeg(element.RotationAngleDeg.Value);
            }
            return (double)element.Rotation;
        }

        public static bool IsArbitraryNonOrthogonalRotation(LabelElement element)
        {
            if (element == null || !element.RotationAngleDeg.HasValue) return false;
            return !TryGetOrthogonalRotation(element.RotationAngleDeg.Value, out _);
        }

        /// <summary>
        /// Canonical writer rule (T2.28): orthogonal angles map back to Rotation enum and clear RotationAngleDeg;
        /// non-orthogonal angles store normalized [0, 360) in RotationAngleDeg and keep Rotation at nearest/Deg0.
        /// </summary>
        public static void SetRotationAngle(LabelElement element, double angleDeg)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            var rounded = NormalizeAngleDeg(Math.Round(NormalizeAngleDeg(angleDeg), 3, MidpointRounding.AwayFromZero));
            if (TryGetOrthogonalRotation(rounded, out var ortho))
            {
                element.Rotation = ortho;
                element.RotationAngleDeg = null;
            }
            else
            {
                element.Rotation = RotationDegrees.Deg0;
                element.RotationAngleDeg = rounded;
            }
        }

        public static (double Ax, double Ay) GetAnchorNormalizedOffset(ElementAnchorPoint anchor)
        {
            return anchor switch
            {
                ElementAnchorPoint.TopLeft => (0.0, 0.0),
                ElementAnchorPoint.TopCenter => (0.5, 0.0),
                ElementAnchorPoint.TopRight => (1.0, 0.0),
                ElementAnchorPoint.MiddleLeft => (0.0, 0.5),
                ElementAnchorPoint.MiddleCenter => (0.5, 0.5),
                ElementAnchorPoint.MiddleRight => (1.0, 0.5),
                ElementAnchorPoint.BottomLeft => (0.0, 1.0),
                ElementAnchorPoint.BottomCenter => (0.5, 1.0),
                ElementAnchorPoint.BottomRight => (1.0, 1.0),
                _ => (0.0, 0.0)
            };
        }

        /// <summary>
        /// Computes the anchor point coordinates in template mm on an element's unrotated box.
        /// </summary>
        public static (double AnchorXMm, double AnchorYMm) ComputeAnchorPointMm(
            double xMm, double yMm, double widthMm, double heightMm, ElementAnchorPoint anchor)
        {
            var (ax, ay) = GetAnchorNormalizedOffset(anchor);
            return (xMm + widthMm * ax, yMm + heightMm * ay);
        }

        /// <summary>
        /// Given a fixed anchor point and dynamic content dimensions (widthMm, heightMm),
        /// returns the unrotated top-left (XMm, YMm) that keeps the anchor pinned.
        /// </summary>
        public static (double XMm, double YMm) ComputeTopLeftForAnchor(
            double anchorXMm, double anchorYMm, double contentWidthMm, double contentHeightMm, ElementAnchorPoint anchor)
        {
            var (ax, ay) = GetAnchorNormalizedOffset(anchor);
            return (anchorXMm - contentWidthMm * ax, anchorYMm - contentHeightMm * ay);
        }

        /// <summary>
        /// Computes the axis-aligned bounding box in template mm after rotating (x, y, w, h)
        /// clockwise by angleDeg around its pivot (center when arbitrary angle on TopLeft, or anchor point).
        /// </summary>
        public static (double MinX, double MinY, double Width, double Height) ComputeRotatedAabbMm(
            double xMm, double yMm, double widthMm, double heightMm, double angleDeg, ElementAnchorPoint anchor)
        {
            var norm = NormalizeAngleDeg(angleDeg);
            if (Math.Abs(norm) <= AngleEpsilon)
            {
                return (xMm, yMm, widthMm, heightMm);
            }

            // Pivot around center of box so visual box stays intuitive when rotating arbitrarily
            var cx = xMm + widthMm * 0.5;
            var cy = yMm + heightMm * 0.5;
            if (anchor != ElementAnchorPoint.TopLeft)
            {
                var (ax, ay) = ComputeAnchorPointMm(xMm, yMm, widthMm, heightMm, anchor);
                cx = ax;
                cy = ay;
            }

            var rad = norm * Math.PI / 180.0;
            var cos = Math.Cos(rad);
            var sin = Math.Sin(rad);

            var cornersX = new[] { xMm, xMm + widthMm, xMm + widthMm, xMm };
            var cornersY = new[] { yMm, yMm, yMm + heightMm, yMm + heightMm };

            var minX = double.PositiveInfinity;
            var minY = double.PositiveInfinity;
            var maxX = double.NegativeInfinity;
            var maxY = double.NegativeInfinity;

            for (var i = 0; i < 4; i++)
            {
                var dx = cornersX[i] - cx;
                var dy = cornersY[i] - cy;
                var rx = cx + dx * cos - dy * sin;
                var ry = cy + dx * sin + dy * cos;
                if (rx < minX) minX = rx;
                if (ry < minY) minY = ry;
                if (rx > maxX) maxX = rx;
                if (ry > maxY) maxY = ry;
            }

            return (minX, minY, Math.Max(0.0, maxX - minX), Math.Max(0.0, maxY - minY));
        }

        /// <summary>
        /// Snap an arbitrary rotation angle to nearest 15-degree step (for Shift + rotate handle).
        /// </summary>
        public static double SnapAngle15Deg(double angleDeg)
        {
            var snapped = Math.Round(angleDeg / 15.0) * 15.0;
            return NormalizeAngleDeg(snapped);
        }
    }

    /// <summary>
    /// REQ-DES-13 (T2.28): Core transactional helpers for creating, ungrouping, moving, scaling, and cleaning up element groups.
    /// </summary>
    public static class ElementGroupService
    {
        public static bool UsesGroupOrGuideFeatures(LabelTemplate? template)
        {
            if (template == null) return false;
            return (template.Groups != null && template.Groups.Count > 0) ||
                   (template.Guides != null && template.Guides.Count > 0);
        }

        public static ElementGroup? FindGroupByElementId(LabelTemplate? template, string? elementId)
        {
            if (template?.Groups == null || string.IsNullOrWhiteSpace(elementId)) return null;
            foreach (var g in template.Groups)
            {
                if (g?.MemberElementIds != null && g.MemberElementIds.Contains(elementId!))
                {
                    return g;
                }
            }
            return null;
        }

        public static IReadOnlyList<LabelElement> GetGroupMembers(LabelTemplate template, ElementGroup group)
        {
            var result = new List<LabelElement>();
            if (template?.Elements == null || group?.MemberElementIds == null) return result;
            var idSet = new HashSet<string>(group.MemberElementIds, StringComparer.Ordinal);
            foreach (var el in template.Elements)
            {
                if (el != null && idSet.Contains(el.Id))
                {
                    result.Add(el);
                }
            }
            return result;
        }

        public static bool TryCreateGroup(
            LabelTemplate template,
            IReadOnlyList<string> elementIds,
            out ElementGroup? createdGroup,
            out string? errorMessage)
        {
            createdGroup = null;
            errorMessage = null;

            if (template == null)
            {
                errorMessage = "模板为空。";
                return false;
            }

            if (elementIds == null || elementIds.Count < 2)
            {
                errorMessage = "编组至少需要选中 2 个元素。";
                return false;
            }

            var distinctIds = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in elementIds)
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (seen.Add(id)) distinctIds.Add(id);
            }

            if (distinctIds.Count < 2)
            {
                errorMessage = "编组至少需要 2 个不重复的有效元素。";
                return false;
            }

            var byId = new Dictionary<string, LabelElement>(StringComparer.Ordinal);
            if (template.Elements != null)
            {
                foreach (var el in template.Elements)
                {
                    if (el != null && !string.IsNullOrWhiteSpace(el.Id))
                    {
                        byId[el.Id] = el;
                    }
                }
            }

            string? commonLayerId = null;
            var layers = TemplateLayerResolver.GetEffectiveLayers(template);
            var layerById = layers.ToDictionary(l => l.Id, StringComparer.Ordinal);
            var defaultLayerId = layers.Count > 0 ? layers[0].Id : LabelLayer.DefaultLayerId;

            foreach (var id in distinctIds)
            {
                if (!byId.TryGetValue(id, out var el))
                {
                    errorMessage = $"元素「{id}」不存在，无法编组。";
                    return false;
                }

                if (FindGroupByElementId(template, id) != null)
                {
                    errorMessage = $"元素「{el.Name ?? el.Id}」已属于其他编组，请先取消原编组。";
                    return false;
                }

                var effectiveLayerId = string.IsNullOrWhiteSpace(el.LayerId) ? defaultLayerId : el.LayerId!;
                if (layerById.TryGetValue(effectiveLayerId, out var layer) && layer.IsLocked)
                {
                    errorMessage = $"图层「{layer.Name}」已锁定，无法编组其中的元素。";
                    return false;
                }

                if (commonLayerId == null)
                {
                    commonLayerId = effectiveLayerId;
                }
                else if (!string.Equals(commonLayerId, effectiveLayerId, StringComparison.Ordinal))
                {
                    errorMessage = "跨图层的元素不能直接编组，请先将其移动到同一图层。";
                    return false;
                }
            }

            template.Groups ??= new List<ElementGroup>();
            var nextNum = 1;
            var existingNames = new HashSet<string>(template.Groups.Where(g => g != null).Select(g => g.Name), StringComparer.Ordinal);
            while (existingNames.Contains($"编组 {nextNum}"))
            {
                nextNum++;
            }

            // Preserve element order in template.Elements
            var orderedIds = new List<string>();
            if (template.Elements != null)
            {
                foreach (var el in template.Elements)
                {
                    if (el != null && seen.Contains(el.Id))
                    {
                        orderedIds.Add(el.Id);
                    }
                }
            }

            createdGroup = new ElementGroup
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = $"编组 {nextNum}",
                MemberElementIds = orderedIds
            };
            template.Groups.Add(createdGroup);
            return true;
        }

        public static bool Ungroup(LabelTemplate template, string groupId)
        {
            if (template?.Groups == null || string.IsNullOrWhiteSpace(groupId)) return false;
            var removed = template.Groups.RemoveAll(g => g != null && string.Equals(g.Id, groupId, StringComparison.Ordinal)) > 0;
            if (template.Groups.Count == 0)
            {
                template.Groups = null;
            }
            return removed;
        }

        public static void CleanupGroupsAfterElementChanges(LabelTemplate template)
        {
            if (template?.Groups == null) return;
            var existingIds = new HashSet<string>(
                (template.Elements ?? new List<LabelElement>()).Where(e => e != null).Select(e => e.Id),
                StringComparer.Ordinal);

            for (var i = template.Groups.Count - 1; i >= 0; i--)
            {
                var g = template.Groups[i];
                if (g == null || g.MemberElementIds == null)
                {
                    template.Groups.RemoveAt(i);
                    continue;
                }

                g.MemberElementIds.RemoveAll(id => !existingIds.Contains(id));
                if (g.MemberElementIds.Count < 2)
                {
                    template.Groups.RemoveAt(i);
                }
            }

            if (template.Groups.Count == 0)
            {
                template.Groups = null;
            }
        }

        public static void MoveGroup(LabelTemplate template, string groupId, double dxMm, double dyMm)
        {
            if (template?.Groups == null || !CanvasGeometryHelper.IsFinite(dxMm) || !CanvasGeometryHelper.IsFinite(dyMm)) return;
            var group = template.Groups.FirstOrDefault(g => g != null && string.Equals(g.Id, groupId, StringComparison.Ordinal));
            if (group == null) return;

            foreach (var member in GetGroupMembers(template, group))
            {
                member.XMm = Math.Round(member.XMm + dxMm, 3);
                member.YMm = Math.Round(member.YMm + dyMm, 3);
            }
        }

        public static void ScaleGroup(
            LabelTemplate template,
            string groupId,
            double scaleX,
            double scaleY,
            double originXMm,
            double originYMm,
            double minSizeMm = 1.0)
        {
            if (template?.Groups == null) return;
            if (!CanvasGeometryHelper.IsFinite(scaleX) || !CanvasGeometryHelper.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0) return;

            var group = template.Groups.FirstOrDefault(g => g != null && string.Equals(g.Id, groupId, StringComparison.Ordinal));
            if (group == null) return;

            var members = GetGroupMembers(template, group);
            // If any member has non-orthogonal rotation, use uniform scale factor to avoid skewing rotated geometry
            var hasArbitraryRotation = members.Any(CanvasGeometryHelper.IsArbitraryNonOrthogonalRotation);
            var effScaleX = hasArbitraryRotation ? Math.Sqrt(scaleX * scaleY) : scaleX;
            var effScaleY = hasArbitraryRotation ? effScaleX : scaleY;

            foreach (var member in members)
            {
                var newX = originXMm + (member.XMm - originXMm) * effScaleX;
                var newY = originYMm + (member.YMm - originYMm) * effScaleY;
                var newW = Math.Max(minSizeMm, member.WidthMm * effScaleX);
                var newH = Math.Max(minSizeMm, member.HeightMm * effScaleY);
                member.XMm = Math.Round(newX, 3);
                member.YMm = Math.Round(newY, 3);
                member.WidthMm = Math.Round(newW, 3);
                member.HeightMm = Math.Round(newH, 3);
            }
        }

        /// <summary>
        /// Validates T2.28 groups, guides, anchors, and arbitrary rotation angles (fail-closed).
        /// </summary>
        public static List<(string? ElementId, string Message)> ValidateCanvasInteractionMetadata(LabelTemplate template)
        {
            var issues = new List<(string? ElementId, string Message)>();
            if (template == null) return issues;

            var elements = template.Elements ?? new List<LabelElement>();
            var elementById = new Dictionary<string, LabelElement>(StringComparer.Ordinal);
            foreach (var el in elements)
            {
                if (el == null) continue;
                if (!string.IsNullOrWhiteSpace(el.Id))
                {
                    elementById[el.Id] = el;
                }

                if (!Enum.IsDefined(typeof(ElementAnchorPoint), el.AnchorPoint))
                {
                    issues.Add((el.Id, $"元素「{el.Name ?? el.Id}」的定位锚点无效。"));
                }

                if (el.RotationAngleDeg.HasValue)
                {
                    var deg = el.RotationAngleDeg.Value;
                    if (!CanvasGeometryHelper.IsFinite(deg) || deg < 0.0 || deg >= 360.0)
                    {
                        issues.Add((el.Id, $"元素「{el.Name ?? el.Id}」的任意旋转角度无效（必须为 [0, 360) 范围内的有限数值）。"));
                    }
                    else if (CanvasGeometryHelper.TryGetOrthogonalRotation(deg, out var ortho) && el.Rotation != ortho)
                    {
                        issues.Add((el.Id, $"元素「{el.Name ?? el.Id}」的旋转角度字段与正交旋转枚举存在冲突。"));
                    }
                }
            }

            if (template.Groups != null)
            {
                var seenGroupIds = new HashSet<string>(StringComparer.Ordinal);
                var elementToGroup = new Dictionary<string, string>(StringComparer.Ordinal);
                var layers = TemplateLayerResolver.GetEffectiveLayers(template);
                var defaultLayerId = layers.Count > 0 ? layers[0].Id : LabelLayer.DefaultLayerId;

                foreach (var g in template.Groups)
                {
                    if (g == null)
                    {
                        issues.Add((null, "模板编组集合包含无效的空记录。"));
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(g.Id))
                    {
                        issues.Add((null, "模板编组缺少有效的唯一标识（Id）。"));
                        continue;
                    }
                    if (!seenGroupIds.Add(g.Id))
                    {
                        issues.Add((null, $"模板包含重复的编组标识「{g.Id}」。"));
                        continue;
                    }
                    if (g.MemberElementIds == null || g.MemberElementIds.Count < 2)
                    {
                        issues.Add((null, $"编组「{g.Name ?? g.Id}」至少需要包含 2 个有效成员元素。"));
                        continue;
                    }

                    var seenMembers = new HashSet<string>(StringComparer.Ordinal);
                    string? expectedLayerId = null;
                    foreach (var memberId in g.MemberElementIds)
                    {
                        if (string.IsNullOrWhiteSpace(memberId) || !elementById.TryGetValue(memberId, out var member))
                        {
                            issues.Add((memberId, $"编组「{g.Name ?? g.Id}」引用了不存在的元素「{memberId}」。"));
                            continue;
                        }
                        if (!seenMembers.Add(memberId))
                        {
                            issues.Add((memberId, $"编组「{g.Name ?? g.Id}」包含重复成员「{member.Name ?? memberId}」。"));
                            continue;
                        }
                        if (elementToGroup.TryGetValue(memberId, out var otherGroup))
                        {
                            issues.Add((memberId, $"元素「{member.Name ?? memberId}」同时属于多个编组（{otherGroup} 与 {g.Id}）。"));
                            continue;
                        }
                        elementToGroup[memberId] = g.Id;

                        var memberLayerId = string.IsNullOrWhiteSpace(member.LayerId) ? defaultLayerId : member.LayerId!;
                        if (expectedLayerId == null)
                        {
                            expectedLayerId = memberLayerId;
                        }
                        else if (!string.Equals(expectedLayerId, memberLayerId, StringComparison.Ordinal))
                        {
                            issues.Add((memberId, $"编组「{g.Name ?? g.Id}」包含跨图层成员元素，不允许跨层编组。"));
                        }
                    }
                }
            }

            if (template.Guides != null)
            {
                var seenGuideIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var guide in template.Guides)
                {
                    if (guide == null)
                    {
                        issues.Add((null, "模板参考线集合包含无效的空记录。"));
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(guide.Id) || !seenGuideIds.Add(guide.Id))
                    {
                        issues.Add((null, "模板参考线缺少唯一标识或存在重复标识。"));
                    }
                    if (!Enum.IsDefined(typeof(GuideOrientation), guide.Orientation))
                    {
                        issues.Add((null, $"参考线「{guide.Id}」的方向定义无效。"));
                    }
                    if (!CanvasGeometryHelper.IsFinite(guide.PositionMm))
                    {
                        issues.Add((null, $"参考线「{guide.Id}」的位置坐标包含非有限数值。"));
                    }
                }
            }

            return issues;
        }
    }
}
