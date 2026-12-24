using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DeskGrid
{
    public static class InputDialog
    {
        public static string Show(string title, string prompt, string initial, Window owner)
        {
            Window win = new Window();
            win.Title = title;
            win.Width = 410;
            win.SizeToContent = SizeToContent.Height;
            win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (owner != null && owner.IsVisible) win.Owner = owner;
            else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            win.ResizeMode = ResizeMode.NoResize;
            win.WindowStyle = WindowStyle.SingleBorderWindow;
            win.Topmost = true;
            win.Background = new SolidColorBrush(Color.FromRgb(246, 248, 251));
            win.FontFamily = new FontFamily("Microsoft YaHei UI");
            win.FontSize = 13;

            Border root = new Border();
            root.Padding = new Thickness(22, 18, 22, 18);
            StackPanel panel = new StackPanel();

            TextBlock label = new TextBlock();
            label.Text = prompt;
            label.Foreground = new SolidColorBrush(Color.FromRgb(40, 48, 62));
            label.Margin = new Thickness(0, 0, 0, 10);
            panel.Children.Add(label);

            TextBox tb = new TextBox();
            tb.Text = initial ?? "";
            tb.Height = 34;
            tb.Padding = new Thickness(10, 5, 10, 5);
            tb.VerticalContentAlignment = VerticalAlignment.Center;
            panel.Children.Add(tb);

            StackPanel buttons = new StackPanel();
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = new Thickness(0, 18, 0, 0);

            Button ok = new Button();
            ok.Content = "确定";
            ok.Width = 84;
            ok.Height = 32;
            ok.Margin = new Thickness(0, 0, 10, 0);
            ok.IsDefault = true;
            ok.Click += delegate(object s, RoutedEventArgs e) { win.DialogResult = true; win.Close(); };

            Button cancel = new Button();
            cancel.Content = "取消";
            cancel.Width = 84;
            cancel.Height = 32;
            cancel.IsCancel = true;
            cancel.Click += delegate(object s, RoutedEventArgs e) { win.DialogResult = false; win.Close(); };

            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            root.Child = panel;
            win.Content = root;

            win.Loaded += delegate(object s, RoutedEventArgs e) { tb.Focus(); tb.SelectAll(); };
            tb.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) { win.DialogResult = true; win.Close(); e.Handled = true; }
                else if (e.Key == Key.Escape) { win.DialogResult = false; win.Close(); e.Handled = true; }
            };

            bool? result = win.ShowDialog();
            if (result == true) return tb.Text.Trim();
            return null;
        }

        public static void ShowHelp(Window owner)
        {
            string msg =
                "【桌面格子 · 使用说明】\r\n\r\n" +
                "1. 添加内容：把桌面或文件夹里的快捷方式、软件、文件、文件夹直接拖进格子；也可以点右上角“＋”图标添加，或右键格子选“添加”。\r\n\r\n" +
                "2. 原图标安全：导入时会复制一份快捷方式到软件自己的数据目录，绝不会删除或移动你桌面上的原图标。删除格子里的图标同样不影响原文件。需要恢复桌面图标时，右键格子里的图标选“在桌面创建快捷方式”。\r\n\r\n" +
                "3. 调整分区：拖动顶部标题栏移动位置；拖动右下角斜纹调整大小；双击标题栏或点折叠按钮收起/展开（带平滑过渡）。右键分区可重命名、换颜色、设置图标大小、显示样式、尺寸预设、锁定位置、此分区总在最前、全屏自动隐藏。锁定后按住 Alt 仍可临时拖动标题栏。在格子上按住 Ctrl 滚动滚轮可连续放大 / 缩小图标（每格 2 像素，范围 26 ~ 68，不会过大也不会过小）；右键「图标大小」里有滑块可拖动调节。\r\n\r\n" +
                "4. 外观与透明度：右键分区 →“外观主题”可选深色 / 浅色 / 跟随系统（切换带渐变过渡）；“毛玻璃背景”开启 Windows 原生亚克力模糊（Windows 11 下为原生圆角 + 系统硬件合成，四角与面板圆角吻合、拖动更顺滑），“毛玻璃强度”可选轻 / 中 / 强；“分区透明度”可选 100% / 85% / 75% / 60% / 45%。托盘菜单的“外观与主题”里也能改。系统关闭动画效果时，所有过渡会自动变为即时切换。\r\n\r\n" +
                "5. 整理图标：双击打开；格子内按住图标拖动可排序（出现插入提示线）；拖到另一个分区可直接移动并放到指定位置；也可右键“移动到分区”。拖动图标靠近列表上/下边缘会自动滚动。滚轮滚动带平滑缓动，滚动区上下有渐隐提示，滚动条悬停时更清晰。右键还能打开所在位置、改名、重新定位目标、移除；选中后按 Delete 移除。\r\n\r\n" +
                "6. 失效图标：原软件被卸载或移动后，图标变淡并标出“失效”。右键该图标选“重新定位目标（修复失效图标）…”重新选择即可修复。\r\n\r\n" +
                "7. 桌面层与全屏：分区平时待在桌面层（普通窗口下方），按 Win+D 回到桌面时仍显示在桌面图标上方。打开全屏应用/游戏/全屏视频时分区自动隐藏，退出全屏后自动恢复；可在右键菜单或托盘开关。\r\n\r\n" +
                "8. 吸附对齐与参考线：拖动分区靠近屏幕边缘/中线或其他分区的边缘/中线时自动吸附，并显示蓝色对齐参考线；与其他分区保持间距时会标注“间距 12 px”；拖动/缩放时还会显示当前位置或尺寸小标签。右键或托盘可开关“拖动吸附对齐”。\r\n\r\n" +
                "9. 多套布局：摆好分区后，右键或托盘 →“多套布局”→“保存当前布局为新方案…”输入名称保存。之后在“切换布局”里一键平滑切换；菜单会标出当前正在使用的布局，手动拖动/缩放后自动取消标记。“用当前排列更新布局”可覆盖，“删除布局”可移除。布局只记录位置、大小和折叠状态，不影响图标内容。\r\n\r\n" +
                "10. 撤销操作：按 Ctrl+Z（或右键/托盘的“撤销上一步操作”）可撤销最近一次拖动、缩放、排序、跨区移动、移除图标、删除分区或切换布局。移除/移动/删除/切换布局后的提示条上也有“撤销”按钮，点一下即可还原。\r\n\r\n" +
                "11. 配置备份：“配置备份”可“导出配置…”（生成 zip，含配置、布局、外观和快捷方式副本）与“导入配置…”（恢复到当前电脑；会替换当前分区与设置，但不删除原文件）。\r\n\r\n" +
                "12. 系统托盘（右下角图标）：新建分区、把未整理的桌面快捷方式放到新分区、一键整齐排列、撤销、外观与主题、多套布局、吸附对齐、导出/导入配置、锁定位置、全屏自动隐藏、开机启动、显示/隐藏全部分区（Ctrl+Alt+G）。\r\n\r\n" +
                "13. 屏幕变化：修改分辨率或插拔外接显示器后，跑到屏幕外的分区会自动收回可见范围。\r\n\r\n" +
                "所有分区的位置、大小、颜色、样式、主题外观、布局方案和内容都会自动保存，重启后自动恢复。";
            if (owner != null)
                MessageBox.Show(owner, msg, "桌面格子 · 使用说明", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                MessageBox.Show(msg, "桌面格子 · 使用说明", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
