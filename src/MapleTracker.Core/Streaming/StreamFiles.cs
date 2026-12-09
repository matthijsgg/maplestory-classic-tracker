using System.Text;
using System.Text.Json;

namespace MapleTracker.Core.Streaming;

/// <summary>The stream view's choices (Settings → Display → Stream view).</summary>
public sealed class StreamSettings
{
    /// <summary>Off by default: nothing is written until the player turns it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>The sections shown, by section id ("exp", "profit", …), in display order.</summary>
    public List<string> Sections { get; set; } = ["exp", "profit", "kills", "map"];
}

/// <summary>One line of the stream view: a section's compact line ("1.24M/h · Lv 42m") with its title and colour.</summary>
/// <param name="Color">The section's colour as "#rrggbb".</param>
public sealed record StreamLine(string Id, string Title, string Text, string Color);

/// <summary>
/// Writes the stream view for OBS (or any streaming program) into a folder on this PC: no server, no network.
/// <list type="bullet">
/// <item><see cref="TextFile"/>: one line per section, for a text source that reads from a file.</item>
/// <item><see cref="PageFile"/>: a styled page for a browser source (local file). It loads <see cref="DataFile"/>
/// again every second; browsers allow a local page to load a script next to it, but not to read a file.</item>
/// </list>
/// Every file is written to a temporary name first and then moved into place, so a program reading it never sees
/// half a file.
/// </summary>
public sealed class StreamFiles(string folder)
{
    public const string TextFile = "stream.txt";
    public const string DataFile = "stream-data.js";
    public const string PageFile = "stream.html";

    /// <summary>The page reads the data as JavaScript calling this function.</summary>
    public const string Callback = "mapleTrackerStream";

    private string? _text;
    private bool _pageWritten;

    public static string DefaultFolder => Path.Combine(AppInfo.SettingsDirectory, "stream");

    public string Folder => folder;

    /// <summary>Writes the latest lines. Call about once a second while the stream view is on.</summary>
    public void Write(IReadOnlyList<StreamLine> lines, DateTimeOffset at)
    {
        Directory.CreateDirectory(folder);
        if (!_pageWritten)
        {
            // Written once per start, so a newer version's page replaces an older one.
            WriteAtomic(PageFile, Page());
            _pageWritten = true;
        }
        var text = Text(lines);
        if (text != _text)
        {
            WriteAtomic(TextFile, text);
            _text = text;
        }
        // Every time: the page dims when the time in it gets old (MapleTracker closed).
        WriteAtomic(DataFile, Data(lines, at));
    }

    /// <summary>"EXP  1.24M/h · Lv 42m", one line per section.</summary>
    public static string Text(IReadOnlyList<StreamLine> lines) =>
        string.Concat(lines.Select(l => $"{l.Title}  {l.Text}{Environment.NewLine}"));

    /// <summary>The data for the page: <c>mapleTrackerStream({"at":…,"lines":[…]});</c></summary>
    public static string Data(IReadOnlyList<StreamLine> lines, DateTimeOffset at)
    {
        var json = JsonSerializer.Serialize(new
        {
            at = at.ToUnixTimeMilliseconds(),
            lines = lines.Select(l => new { id = l.Id, title = l.Title, text = l.Text, color = l.Color }),
        });
        return $"{Callback}({json});\n";
    }

    private void WriteAtomic(string name, string content)
    {
        var path = Path.Combine(folder, name);
        var temp = path + ".tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// The browser-source page. <c>stream.html?row</c> puts all lines on one row; <c>?size=18</c> sets the text size;
    /// <c>?bare</c> drops the dark card behind the text.
    /// </summary>
    public static string Page() => """
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <title>MapleTracker stream view</title>
        <style>
          html, body { margin: 0; background: transparent; overflow: hidden; }
          body { font-family: "Segoe UI", Arial, sans-serif; font-size: var(--size, 16px); color: #f2f2f2;
                 font-variant-numeric: tabular-nums; }
          #card { display: inline-flex; flex-direction: column; gap: .3em; padding: .55em .9em;
                  background: rgba(20, 22, 28, .82); border: 1px solid rgba(255, 255, 255, .12); border-radius: .6em;
                  transition: opacity .4s; }
          body.row #card { flex-direction: row; gap: 1.1em; align-items: center; }
          body.bare #card { background: none; border: none; text-shadow: 0 0 3px #000, 0 0 3px #000, 0 1px 2px #000; }
          .line { display: flex; align-items: center; white-space: nowrap; }
          .dot { width: .55em; height: .55em; border-radius: 50%; margin-right: .5em; flex: none; }
          .title { color: #a9adb8; margin-right: .5em; }
          .text { font-weight: 600; }
          #card.stale { opacity: .35; }
          #card:empty { display: none; }
        </style>
        </head>
        <body>
        <div id="card"></div>
        <script>
          var query = new URLSearchParams(location.search);
          if (query.has("row")) document.body.classList.add("row");
          if (query.has("bare")) document.body.classList.add("bare");
          if (query.get("size")) document.body.style.setProperty("--size", parseFloat(query.get("size")) + "px");
          var card = document.getElementById("card");
          var lastAt = 0;
          window.mapleTrackerStream = function (data) {
            lastAt = data.at;
            card.textContent = "";
            data.lines.forEach(function (l) {
              var line = document.createElement("div"); line.className = "line";
              var dot = document.createElement("span"); dot.className = "dot"; dot.style.background = l.color;
              var title = document.createElement("span"); title.className = "title"; title.textContent = l.title;
              var text = document.createElement("span"); text.className = "text"; text.textContent = l.text;
              line.appendChild(dot); line.appendChild(title); line.appendChild(text);
              card.appendChild(line);
            });
            card.classList.toggle("stale", Date.now() - lastAt > 15000);
          };
          function load() {
            var s = document.createElement("script");
            s.src = "stream-data.js?" + Date.now();
            s.onload = s.onerror = function () { s.remove(); card.classList.toggle("stale", Date.now() - lastAt > 15000); };
            document.head.appendChild(s);
          }
          load();
          setInterval(load, 1000);
        </script>
        </body>
        </html>
        """;
}
