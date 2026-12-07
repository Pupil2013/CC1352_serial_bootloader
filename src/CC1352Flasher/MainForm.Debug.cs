namespace CC1352Flasher;

internal sealed partial class MainForm
{
    /// <summary>调试用：依次渲染每个页面到 PNG。</summary>
    public async Task SaveScreenshotsAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        for (int i = 0; i < _pages.Count; i++)
        {
            _nav.SelectedIndex = i;
            await Task.Delay(300);
            using var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            bmp.Save(Path.Combine(dir, $"page{i}.png"));
            if (_pages[i] is Panel { AutoScroll: true } sp)
            {
                sp.AutoScrollPosition = new Point(0, 10000);
                await Task.Delay(300);
                using var b2 = new Bitmap(Width, Height);
                DrawToBitmap(b2, new Rectangle(0, 0, Width, Height));
                b2.Save(Path.Combine(dir, $"page{i}_bottom.png"));
            }
        }
        if (_pages[0] is Control host)
        {
            _nav.SelectedIndex = 0;
            foreach (var sp in host.Controls.OfType<Panel>().Where(p => p.AutoScroll)) sp.AutoScrollPosition = new Point(0, 10000);
            await Task.Delay(300);
            using var bmp2 = new Bitmap(Width, Height);
            DrawToBitmap(bmp2, new Rectangle(0, 0, Width, Height));
            bmp2.Save(Path.Combine(dir, "page0_scrolled.png"));
        }
        Close();
    }
}
