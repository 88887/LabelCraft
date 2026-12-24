using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using LabelCraft.Desktop;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public class IndustrialCoolGrayThemeTests
    {
        private static void RunSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.Current == null)
                    {
                        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    }
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                throw new Exception("STA UI test failed.", captured);
            }
        }

        private static string HexOf(Brush brush)
        {
            var solid = Assert.IsType<SolidColorBrush>(brush);
            return $"#{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}";
        }

        [Fact]
        public void TC_UI_37_FluentLightPalette_UsesFourLevelIndustrialCoolGrayHierarchy_AndPreservesWhiteLabelPaper()
        {
            RunSta(() =>
            {
                var win = new MainWindow();
                try
                {
                    Assert.Equal("#E5EAF0", HexOf((Brush)win.FindResource("SurfaceChromeBrush")));
                    Assert.Equal("#EDF1F6", HexOf((Brush)win.FindResource("SurfaceChromeInactiveBrush")));
                    Assert.Equal("#E9EDF3", HexOf((Brush)win.FindResource("SurfaceStatusBarBrush")));
                    Assert.Equal("#EFF2F6", HexOf((Brush)win.FindResource("SurfacePanelBrush")));
                    Assert.Equal("#E4E9F0", HexOf((Brush)win.FindResource("SurfaceRulerBrush")));
                    Assert.Equal("#D6DDE6", HexOf((Brush)win.FindResource("CanvasWorkspaceBrush")));
                    Assert.Equal("#FFFFFF", HexOf((Brush)win.FindResource("SurfaceWhiteBrush")));
                    Assert.Equal("#C9D2DD", HexOf((Brush)win.FindResource("HairlineBorderBrush")));

                    var dotted = Assert.IsType<DrawingBrush>(win.FindResource("DottedCanvasBackgroundBrush"));
                    var group = Assert.IsType<DrawingGroup>(dotted.Drawing);
                    Assert.Equal(2, group.Children.Count);
                    var bgDrawing = Assert.IsType<GeometryDrawing>(group.Children[0]);
                    var dotDrawing = Assert.IsType<GeometryDrawing>(group.Children[1]);
                    Assert.Equal("#D6DDE6", HexOf(bgDrawing.Brush));
                    Assert.Equal("#B8C3D0", HexOf(dotDrawing.Brush));

                    // Window shell, merged title bar, template tabs bar, and AI panel use Scheme A hierarchy
                    Assert.Equal("#EFF2F6", HexOf(win.Background));
                    Assert.Equal("#E5EAF0", HexOf(win.MergedTitleBar.Background));
                    Assert.Equal("#E5EAF0", HexOf(win.TemplateTabsBar.Background));
                    Assert.Equal("#EFF2F6", HexOf(win.AiAssistantPanel.Background));

                    // Physical thermal label paper canvas must remain pure white #FFFFFF
                    var labelSurface = Assert.IsType<Grid>(win.FindName("DesignerCanvasSurface"));
                    Assert.Equal("#FFFFFF", HexOf(labelSurface.Background));
                }
                finally
                {
                    win.Close();
                }
            });
        }

        [Fact]
        public void TC_UI_38_DualModes_Toolbars_Rulers_Tabs_ReadOnlyGuard_AndAllDialogs_UseSchemeAHierarchyWithoutRegression()
        {
            RunSta(() =>
            {
                var win = new MainWindow();
                try
                {
                    // 1. Design mode chrome: toolbars, left sidebar, rulers, status bar
                    var designerPanel = Assert.IsType<Grid>(win.FindName("DesignerPanel"));
                    Assert.Equal(Visibility.Visible, designerPanel.Visibility);

                    var toolbarRow0 = designerPanel.Children.OfType<Border>().First(b => Grid.GetRow(b) == 0);
                    var toolbarRow1 = designerPanel.Children.OfType<Border>().First(b => Grid.GetRow(b) == 1);
                    Assert.Equal("#EFF2F6", HexOf(toolbarRow0.Background));
                    Assert.Equal("#EFF2F6", HexOf(toolbarRow1.Background));

                    var workspaceGrid = Assert.IsType<Grid>(win.FindName("DesignerWorkspaceGrid"));
                    var leftSidebar = workspaceGrid.Children.OfType<Border>().First(b => Grid.GetColumn(b) == 0);
                    Assert.Equal("#EFF2F6", HexOf(leftSidebar.Background));

                    var topRulerCanvas = Assert.IsType<Canvas>(win.FindName("DesignerTopRuler"));
                    var leftRulerCanvas = Assert.IsType<Canvas>(win.FindName("DesignerLeftRuler"));
                    var topRulerBorder = Assert.IsType<Border>(((Grid)topRulerCanvas.Parent).Parent);
                    var leftRulerBorder = Assert.IsType<Border>(((Grid)leftRulerCanvas.Parent).Parent);
                    Assert.Equal("#E4E9F0", HexOf(topRulerBorder.Background));
                    Assert.Equal("#E4E9F0", HexOf(leftRulerBorder.Background));

                    var statusBar = win.RootLayoutGrid.Children.OfType<Border>().First(b => Grid.GetRow(b) == 2);
                    Assert.Equal("#E9EDF3", HexOf(statusBar.Background));

                    // 2. Template tabs: create 2nd tab, verify active (#FFFFFF) vs inactive (#EDF1F6), then switch back to tab 0
                    var newBtn = Assert.IsType<Button>(win.FindName("QuickNewTemplateBtn"));
                    newBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var tabsPanel = Assert.IsType<StackPanel>(win.FindName("TemplateTabsPanel"));
                    Assert.Equal(2, tabsPanel.Children.Count);

                    var tabBordersBeforeSwitch = tabsPanel.Children.OfType<Border>().ToList();
                    Assert.Equal("#EDF1F6", HexOf(tabBordersBeforeSwitch[0].Background));
                    Assert.Equal("#FFFFFF", HexOf(tabBordersBeforeSwitch[1].Background));

                    // Click tab 0 to switch active template and confirm colors swap
                    var mouseArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = UIElement.MouseLeftButtonDownEvent
                    };
                    tabBordersBeforeSwitch[0].RaiseEvent(mouseArgs);
                    var tabBordersAfterSwitch = tabsPanel.Children.OfType<Border>().ToList();
                    Assert.Equal("#FFFFFF", HexOf(tabBordersAfterSwitch[0].Background));
                    Assert.Equal("#EDF1F6", HexOf(tabBordersAfterSwitch[1].Background));

                    // 3. Switch to Daily Print mode: verify cool-gray panels & active read-only guard
                    var toggleModeBtn = Assert.IsType<Button>(win.FindName("ToggleModeBtn"));
                    toggleModeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var dailyPanel = Assert.IsType<Grid>(win.FindName("DailyPrintPanel"));
                    Assert.Equal(Visibility.Visible, dailyPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, designerPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, newBtn.Visibility);

                    // Attempt protected design-mode command while in Daily Print mode; tab count and mode must remain unchanged
                    var tabCountBeforeGuard = tabsPanel.Children.Count;
                    newBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(tabCountBeforeGuard, tabsPanel.Children.Count);
                    Assert.Equal(Visibility.Visible, dailyPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, designerPanel.Visibility);

                    var dailyLeftBorder = dailyPanel.Children.OfType<Border>().First(b => Grid.GetColumn(b) == 0);
                    Assert.Equal("#EFF2F6", HexOf(dailyLeftBorder.Background));
                    var dailyDock = Assert.IsType<DockPanel>(dailyLeftBorder.Child);
                    var dailyBottomBar = dailyDock.Children.OfType<Border>().First(b => DockPanel.GetDock(b) == Dock.Bottom);
                    Assert.Equal("#E5EAF0", HexOf(dailyBottomBar.Background));

                    // Switch back to Design mode
                    toggleModeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(Visibility.Visible, designerPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, dailyPanel.Visibility);
                }
                finally
                {
                    win.Close();
                }
            });

            // 4. All 10 desktop dialogs: root shell #EFF2F6, no legacy #DDE2E8 structural borders,
            //    and all chrome header/footer bars (including implicit Grid.Row=0 or nested DockPanel/Grid chrome) adopt Scheme A palette
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var viewsDir = Path.Combine(repoRoot, "src", "LabelCraft.Desktop", "Views");
            Assert.True(Directory.Exists(viewsDir), $"Views directory not found: {viewsDir}");

            var dialogFiles = Directory.GetFiles(viewsDir, "*.xaml", SearchOption.TopDirectoryOnly);
            Assert.Equal(15, dialogFiles.Length);

            var allowedChromeBgs = new[] { "#E5EAF0", "#E9EDF3", "#EFF2F6", "#0066CC" };

            foreach (var file in dialogFiles)
            {
                var fileName = Path.GetFileName(file);
                var doc = XDocument.Load(file);
                var root = doc.Root;
                Assert.NotNull(root);
                Assert.Equal("#EFF2F6", root!.Attribute("Background")?.Value);

                // No legacy #DDE2E8 structural borders anywhere in dialog XAML
                var legacyBorders = doc.Descendants()
                    .Where(e => string.Equals(e.Attribute("BorderBrush")?.Value, "#DDE2E8", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                Assert.Empty(legacyBorders);

                // Check top-level chrome header/footer bars vs nested divider bars distinctly
                var topLevelLayout = root.Elements().FirstOrDefault(e => e.Name.LocalName is "DockPanel" or "Grid");
                Assert.NotNull(topLevelLayout);

                var chromeBars = doc.Descendants()
                    .Where(e => e.Name.LocalName == "Border"
                                && e.Attribute("CornerRadius") == null
                                && (e.Attribute("DockPanel.Dock")?.Value is "Top" or "Bottom"
                                    || e.Attribute("BorderThickness")?.Value is "0,0,0,1" or "0,1,0,0"))
                    .ToList();

                foreach (var bar in chromeBars)
                {
                    var isTopLevelChromeBar = bar.Parent == topLevelLayout;
                    var bg = bar.Attribute("Background")?.Value;
                    var borderBrush = bar.Attribute("BorderBrush")?.Value;

                    if (isTopLevelChromeBar)
                    {
                        // Top-level dialog header/footer bar MUST declare a Scheme A background
                        Assert.False(string.IsNullOrWhiteSpace(bg), $"{fileName} top-level chrome bar is missing Background.");
                        Assert.Contains(allowedChromeBgs, allowed => string.Equals(allowed, bg, StringComparison.OrdinalIgnoreCase));

                        // All non-accent top-level chrome bars MUST declare BorderBrush="#C9D2DD"
                        if (!string.Equals(bg, "#0066CC", StringComparison.OrdinalIgnoreCase))
                        {
                            Assert.Equal("#C9D2DD", borderBrush, ignoreCase: true);
                        }
                    }
                    else
                    {
                        // Nested divider bars may omit Background (transparent), but MUST declare BorderBrush="#C9D2DD"
                        if (!string.IsNullOrWhiteSpace(bg))
                        {
                            Assert.Contains(allowedChromeBgs, allowed => string.Equals(allowed, bg, StringComparison.OrdinalIgnoreCase));
                        }
                        Assert.Equal("#C9D2DD", borderBrush, ignoreCase: true);
                    }
                }
            }
        }
    }
}
