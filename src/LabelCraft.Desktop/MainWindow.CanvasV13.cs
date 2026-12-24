using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;

namespace LabelCraft.Desktop
{
    public partial class MainWindow
    {
        private CanvasFormatPainterAndOrderService.CapturedStyle? _formatPainterStyle;

        private List<string> GetSelectedElementIdsForV13()
        {
            var ids = new List<string>();
            if (_currentLoaded?.Template?.Elements == null) return ids;
            foreach (var idx in GetSelectedElementIndices())
            {
                if (idx >= 0 && idx < _currentLoaded.Template.Elements.Count)
                {
                    var el = _currentLoaded.Template.Elements[idx];
                    if (el != null && !string.IsNullOrWhiteSpace(el.Id))
                    {
                        ids.Add(el.Id);
                    }
                }
            }
            return ids;
        }

        private void NotifyCanvasV13Mutation()
        {
            RefreshElementsTree();
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
        }

        private void OnContextMenuGroupClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var ids = GetSelectedElementIdsForV13();
            var tpl = _currentLoaded.Template;
            var snapshot = _undoRedo.CaptureSnapshot(tpl);
            if (!ElementGroupService.TryCreateGroup(tpl, ids, out var group, out var err))
            {
                StatusBarText.Text = err ?? "无法创建编组。";
                return;
            }
            _undoRedo.PushCapturedSnapshot(snapshot);
            NotifyCanvasV13Mutation();
            StatusBarText.Text = $"已创建「{group!.Name}」（含 {group.MemberElementIds.Count} 个元素）。";
        }

        private void OnContextMenuUngroupClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var ids = GetSelectedElementIdsForV13();
            var tpl = _currentLoaded.Template;
            var groupsToRemove = ids
                .Select(id => ElementGroupService.FindGroupByElementId(tpl, id))
                .Where(g => g != null)
                .Select(g => g!.Id)
                .Distinct()
                .ToList();

            if (groupsToRemove.Count == 0)
            {
                StatusBarText.Text = "当前选中元素未加入编组。";
                return;
            }

            _undoRedo.PushSnapshot(tpl);
            foreach (var gid in groupsToRemove)
            {
                ElementGroupService.Ungroup(tpl, gid);
            }
            NotifyCanvasV13Mutation();
            StatusBarText.Text = $"已取消 {groupsToRemove.Count} 个编组。";
        }

        private void OnContextMenuBringToFrontClick(object sender, RoutedEventArgs e)
            => ApplyZOrderAction("置于顶层", CanvasFormatPainterAndOrderService.BringToFront);

        private void OnContextMenuBringForwardClick(object sender, RoutedEventArgs e)
            => ApplyZOrderAction("上移一层", CanvasFormatPainterAndOrderService.BringForward);

        private void OnContextMenuSendBackwardClick(object sender, RoutedEventArgs e)
            => ApplyZOrderAction("下移一层", CanvasFormatPainterAndOrderService.SendBackward);

        private void OnContextMenuSendToBackClick(object sender, RoutedEventArgs e)
            => ApplyZOrderAction("置于底层", CanvasFormatPainterAndOrderService.SendToBack);

        private void ApplyZOrderAction(string label, System.Func<LabelTemplate, IReadOnlyList<string>, bool> action)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var ids = GetSelectedElementIdsForV13();
            if (ids.Count == 0) return;
            var tpl = _currentLoaded.Template;
            var snapshot = _undoRedo.CaptureSnapshot(tpl);
            if (!action(tpl, ids))
            {
                return;
            }
            _undoRedo.PushCapturedSnapshot(snapshot);
            NotifyCanvasV13Mutation();
            StatusBarText.Text = $"已将选中元素{label}。";
        }

        private void OnContextMenuCopyStyleClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var indices = GetSelectedElementIndices();
            if (indices.Count != 1)
            {
                StatusBarText.Text = "请选择单个元素以复制样式。";
                return;
            }
            var el = _currentLoaded.Template.Elements[indices[0]];
            _formatPainterStyle = CanvasFormatPainterAndOrderService.CaptureStyle(el);
            StatusBarText.Text = _formatPainterStyle != null
                ? $"已复制「{el.Name ?? el.Id}」的样式，选中同类型元素可应用样式。"
                : "无法复制所选元素样式。";
        }

        private void OnContextMenuApplyStyleClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null || _formatPainterStyle == null)
            {
                StatusBarText.Text = "请先复制源元素样式。";
                return;
            }
            var indices = GetSelectedElementIndices();
            if (indices.Count == 0) return;
            var tpl = _currentLoaded.Template;
            var snapshot = _undoRedo.CaptureSnapshot(tpl);
            var applied = 0;
            foreach (var idx in indices)
            {
                if (idx >= 0 && idx < tpl.Elements.Count &&
                    CanvasFormatPainterAndOrderService.TryApplyStyle(_formatPainterStyle, tpl.Elements[idx]))
                {
                    applied++;
                }
            }
            if (applied == 0)
            {
                StatusBarText.Text = "所选元素类型与已复制样式不匹配，未做修改。";
                return;
            }
            _undoRedo.PushCapturedSnapshot(snapshot);
            NotifyCanvasV13Mutation();
            StatusBarText.Text = $"已将样式应用至 {applied} 个同类型元素。";
        }

        private void OnContextMenuAddHorizontalGuideClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var tpl = _currentLoaded.Template;
            _undoRedo.PushSnapshot(tpl);
            var pos = System.Math.Round(tpl.Page.LabelHeightMm * 0.5, 2);
            CanvasFormatPainterAndOrderService.AddGuide(tpl, GuideOrientation.Horizontal, pos);
            NotifyCanvasV13Mutation();
            StatusBarText.Text = $"已在 Y={pos:0.##} mm 添加水平参考线。";
        }

        private void OnContextMenuAddVerticalGuideClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var tpl = _currentLoaded.Template;
            _undoRedo.PushSnapshot(tpl);
            var pos = System.Math.Round(tpl.Page.LabelWidthMm * 0.5, 2);
            CanvasFormatPainterAndOrderService.AddGuide(tpl, GuideOrientation.Vertical, pos);
            NotifyCanvasV13Mutation();
            StatusBarText.Text = $"已在 X={pos:0.##} mm 添加垂直参考线。";
        }

        private void OnContextMenuClearGuidesClick(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode || _currentLoaded == null) return;
            var tpl = _currentLoaded.Template;
            if (tpl.Guides == null || tpl.Guides.Count == 0) return;
            _undoRedo.PushSnapshot(tpl);
            CanvasFormatPainterAndOrderService.ClearGuides(tpl, includeLocked: true);
            NotifyCanvasV13Mutation();
            StatusBarText.Text = "已清除全部参考线。";
        }
    }
}
