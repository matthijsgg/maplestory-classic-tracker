namespace FakeGame;

/// <summary>
/// Development stand-in for the game: shows screenshots 1:1 in a window titled "MapleStory" (the tracker
/// matches that title exactly), so the tracker can be run end to end without the game. With several images, it cycles through them every 3 s.
///   FakeGame.exe image1.png [image2.png ...]
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var images = args.Select(Image.FromFile).ToList();
        if (images.Count == 0) return;

        var box = new PictureBox { Image = images[0], SizeMode = PictureBoxSizeMode.AutoSize };
        var form = new Form
        {
            Text = "MapleStory",
            FormBorderStyle = FormBorderStyle.FixedSingle,
            MaximizeBox = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(20, 20),
            ClientSize = images[0].Size,
        };
        form.Controls.Add(box);
        form.Shown += (_, _) => form.Activate();

        var index = 0;
        var timer = new System.Windows.Forms.Timer { Interval = 3000 };
        timer.Tick += (_, _) => box.Image = images[index = (index + 1) % images.Count];
        if (images.Count > 1) timer.Start();

        Application.Run(form);
    }
}
