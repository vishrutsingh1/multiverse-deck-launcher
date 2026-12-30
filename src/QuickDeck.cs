// Quick Deck - an animated button deck for the Windows desktop.
// Click a button to open a website, folder or app. Right-click for options, drag to move.
// Build it with build.cmd in the folder above; it uses the C# compiler that ships with Windows (C# 5).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Quick Deck")]
[assembly: AssemblyDescription("Animated quick-launch deck for the Windows desktop")]
[assembly: AssemblyVersion("1.0.1.0")]
[assembly: AssemblyFileVersion("1.0.1.0")]

namespace QuickDeck
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (Mutex mutex = new Mutex(true, "QuickDeckWidget", out first))
            {
                if (!first) return; // already running
                if (Native.IsWindows) Native.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new DeckApp());
                GC.KeepAlive(mutex);
            }
        }
    }

    // ------------------------------------------------------------------ settings

    // A button that opens a website, folder, app or file.
    sealed class Quick
    {
        public const int MaxTarget = 1000;
        public string Name;
        public string Target; // a full http(s) address or a full path
        public int Color;     // index into Look.Colors

        public bool IsWeb { get { return IsWebAddress(Target); } }

        static bool IsWebAddress(string text)
        {
            return text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        // Turns what was typed into a full address or path. Returns null if it is neither.
        public static string Normalize(string text)
        {
            text = text.Trim().Trim('"').Trim();
            if (text == "" || text.Length > MaxTarget) return null;
            if (!IsWebAddress(text))
            {
                try
                {
                    bool full = Native.IsWindows
                        ? text.StartsWith(@"\\") || (text.Length > 2 && text[1] == ':' && (text[2] == '\\' || text[2] == '/'))
                        : Path.IsPathRooted(text);
                    if (full) return Path.GetFullPath(text);
                }
                catch (Exception) { return null; } // not a valid path
                if (text.IndexOf(' ') >= 0) return null;
                text = "https://" + text;
                Uri guess;
                if (!Uri.TryCreate(text, UriKind.Absolute, out guess)
                    || guess.Host.IndexOf('.') < 1 || guess.UserInfo != "") return null;
                return text;
            }
            Uri uri;
            return Uri.TryCreate(text, UriKind.Absolute, out uri) && uri.Host != "" ? text : null;
        }

        // linkedin.com -> Linkedin, C:\Work\Reports -> Reports, C:\Apps\Notes.exe -> Notes
        public static string SuggestName(string target)
        {
            string name;
            if (IsWebAddress(target))
            {
                name = new Uri(target).Host;
                if (name.StartsWith("www.")) name = name.Substring(4);
                name = name.Split('.')[0];
                if (name != "") name = char.ToUpperInvariant(name[0]) + name.Substring(1);
            }
            else
            {
                string trimmed = target.TrimEnd('\\', '/');
                name = Directory.Exists(target) ? Path.GetFileName(trimmed) : Path.GetFileNameWithoutExtension(trimmed);
                if (string.IsNullOrEmpty(name)) name = trimmed;
            }
            return name.Length > Settings.MaxName ? name.Substring(0, Settings.MaxName) : name;
        }

        // Returns null on success, or a message to show.
        public string Open()
        {
            string target = Target;
            if (!IsWeb)
            {
                if (Directory.Exists(target)) target = target.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                else if (!File.Exists(target))
                    return "This can't be found any more:\n" + target
                        + "\n\nRight-click the button and choose Edit to pick it again.";
            }
            string chrome = IsWeb ? Chrome.Find() : null;
            if (chrome != null)
            {
                try
                {
                    // AbsoluteUri has no spaces or quotes left in it, so it stays one argument.
                    Launch(new ProcessStartInfo(chrome, "\"" + new Uri(target).AbsoluteUri + "\""));
                    return null;
                }
                catch (Exception) { } // use the default browser instead
            }
            try { Launch(new ProcessStartInfo(target)); return null; }
            catch (Exception e) { return "Windows couldn't open " + Name + ".\n\n" + e.Message; }
        }

        static void Launch(ProcessStartInfo info)
        {
            info.UseShellExecute = true;
            using (Process.Start(info)) { }
        }
    }

    static class Chrome
    {
        // Full path of chrome.exe, or null if Chrome isn't installed.
        public static string Find()
        {
            const string key = @"Software\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe";
            foreach (RegistryKey root in new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using (RegistryKey found = root.OpenSubKey(key))
                    {
                        string path = found == null ? null : found.GetValue(null) as string;
                        if (path != null && File.Exists(path = path.Trim('"'))) return path;
                    }
                }
                catch (Exception) { } // not readable; try the usual folders
            }
            foreach (string folder in new string[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA" })
            {
                string start = Environment.GetEnvironmentVariable(folder);
                if (string.IsNullOrEmpty(start)) continue;
                string path = Path.Combine(start, @"Google\Chrome\Application\chrome.exe");
                if (File.Exists(path)) return path;
            }
            return null;
        }
    }

    enum Arrange
    {
        Row,    // left to right, four to a row
        Column, // top to bottom
        Arc     // an arrow at the screen edge that fans the buttons out in a semicircle
    }

    sealed class Settings
    {
        public const int MaxButtons = 16, MaxName = 24;
        const int MaxFileBytes = 128 * 1024;

        public List<Quick> Buttons = new List<Quick>();
        public bool OnTop;
        public Arrange Layout;
        public const int LongestWait = 600, ShortestDrift = 2, LongestDrift = 300;
        public bool Collide = true;  // the worlds drift together and crash
        public int DriftAfter = 3;   // seconds from opening until they start to move
        public int DriftTime = 11;   // seconds they take to reach each other
        public bool Space;           // stars and a dark sky behind the worlds; otherwise the desktop shows through
        public bool Multiverse = true; // the semicircle's theme: worlds, lightning and collisions
        public bool LeftEdge; // the arrow is on the left edge instead of the right

        // Above other windows rather than part of the desktop.
        public bool Floating { get { return OnTop || Layout == Arrange.Arc; } }
        public bool Placed; // dragged somewhere by the user; otherwise it sits in the top right corner
        public Point At;

        static string Folder(string app)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), app);
        }

        static string FilePath { get { return Path.Combine(Folder("QuickDeck"), "settings.txt"); } }

        public static Settings Load()
        {
            Settings s = Read(FilePath) ?? Read(FilePath + ".bak");
            if (s != null) return s;
            s = new Settings();
            s.Buttons.Add(new Quick { Name = "LinkedIn", Target = "https://www.linkedin.com/", Color = 0 });
            s.Buttons.Add(new Quick { Name = "ChatGPT", Target = "https://chatgpt.com/", Color = 1 });
            s.Buttons.Add(new Quick { Name = "Claude", Target = "https://claude.ai/", Color = 2 });
            return s;
        }

        // Returns null if the file is missing, unreadable, oversized or has no button list.
        static Settings Read(string path)
        {
            Dictionary<string, string> values = new Dictionary<string, string>();
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length > MaxFileBytes) return null;
                foreach (string line in File.ReadAllLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) values[line.Substring(0, eq)] = line.Substring(eq + 1);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }

            int count, x, y;
            if (!Number(values, "buttons", out count) || count < 0) return null;
            Settings s = new Settings();
            for (int i = 1; i <= Math.Min(count, MaxButtons); i++)
            {
                string name, target;
                int color;
                if (!values.TryGetValue("button" + i + "name", out name)
                    || !values.TryGetValue("button" + i + "opens", out target)) continue;
                target = Quick.Normalize(target);
                if (target == null) continue;
                name = Clean(name, MaxName);
                if (!Number(values, "button" + i + "color", out color) || color < 0 || color >= Look.Colors.Length)
                    color = s.FreshColor();
                s.Buttons.Add(new Quick
                    { Name = name == "" ? Quick.SuggestName(target) : name, Target = target, Color = color });
            }
            string text;
            int layout;
            s.OnTop = values.TryGetValue("ontop", out text) && text == "1";
            int seconds;
            s.Collide = !values.TryGetValue("collide", out text) || text != "0";
            if (Number(values, "driftafter", out seconds)) s.DriftAfter = Math.Max(0, Math.Min(LongestWait, seconds));
            if (Number(values, "drifttime", out seconds)) s.DriftTime = Math.Max(ShortestDrift, Math.Min(LongestDrift, seconds));
            s.Space = values.TryGetValue("space", out text) && text == "1";
            s.Multiverse = !values.TryGetValue("multiverse", out text) || text != "0";
            s.LeftEdge = values.TryGetValue("leftedge", out text) && text == "1";
            if (Number(values, "layout", out layout) && layout >= 0 && layout <= 2) s.Layout = (Arrange)layout;
            s.Placed = Number(values, "x", out x) & Number(values, "y", out y);
            s.At = new Point(x, y);
            return s;
        }

        // The least used color, so neighbors look different.
        public int FreshColor()
        {
            int[] used = new int[Look.Colors.Length];
            foreach (Quick q in Buttons) used[q.Color]++;
            int best = 0;
            for (int i = 1; i < used.Length; i++) if (used[i] < used[best]) best = i;
            return best;
        }

        static bool Number(Dictionary<string, string> values, string key, out int number)
        {
            string text;
            number = 0;
            return values.TryGetValue(key, out text)
                && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
        }

        static string Clean(string text, int max)
        {
            StringBuilder kept = new StringBuilder();
            foreach (char c in text)
                if (!char.IsControl(c)) kept.Append(c);
            string result = kept.ToString().Trim();
            return result.Length > max ? result.Substring(0, max).Trim() : result;
        }

        // Writes a complete new file, then swaps it in. Returns null, or the reason it failed.
        public string Save()
        {
            string temp = FilePath + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                using (FileStream file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (StreamWriter writer = new StreamWriter(file, new UTF8Encoding(false)))
                {
                    writer.WriteLine("ontop=" + (OnTop ? "1" : "0"));
                    writer.WriteLine("layout=" + (int)Layout);
                    writer.WriteLine("collide=" + (Collide ? "1" : "0"));
                    writer.WriteLine("driftafter=" + DriftAfter.ToString(CultureInfo.InvariantCulture));
                    writer.WriteLine("drifttime=" + DriftTime.ToString(CultureInfo.InvariantCulture));
                    writer.WriteLine("space=" + (Space ? "1" : "0"));
                    writer.WriteLine("multiverse=" + (Multiverse ? "1" : "0"));
                    writer.WriteLine("leftedge=" + (LeftEdge ? "1" : "0"));
                    if (Placed)
                    {
                        writer.WriteLine("x=" + At.X.ToString(CultureInfo.InvariantCulture));
                        writer.WriteLine("y=" + At.Y.ToString(CultureInfo.InvariantCulture));
                    }
                    writer.WriteLine("buttons=" + Buttons.Count);
                    for (int i = 0; i < Buttons.Count; i++)
                    {
                        writer.WriteLine("button" + (i + 1) + "name=" + Clean(Buttons[i].Name, MaxName));
                        writer.WriteLine("button" + (i + 1) + "opens=" + Clean(Buttons[i].Target, Quick.MaxTarget));
                        writer.WriteLine("button" + (i + 1) + "color=" + Buttons[i].Color);
                    }
                    writer.Flush();
                    file.Flush(true); // on disk before the swap
                }
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak", true);
                else File.Move(temp, FilePath);
                return null;
            }
            catch (Exception e)
            {
                try { File.Delete(temp); } catch (Exception) { }
                return e.Message;
            }
        }
    }

    // "Start with Windows" is a per-user entry, off until the user ticks it.
    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static string Command { get { return "\"" + Application.ExecutablePath + "\""; } }

        public static bool Enabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && string.Equals(key.GetValue("QuickDeck") as string,
                        Command, StringComparison.OrdinalIgnoreCase);
            }
            set
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue("QuickDeck", Command);
                    else key.DeleteValue("QuickDeck", false);
                }
            }
        }
    }

    // ----------------------------------------------------------------- animation

    // A value that moves toward its target like a spring, with a little overshoot.
    sealed class Spring
    {
        public float Value, Target;
        float speed;

        public Spring(float value) { Value = Target = value; }

        public void Snap() { Value = Target; speed = 0; }

        // Returns true while still moving.
        public bool Step(float dt, float stiffness, float damping)
        {
            // Short steps only: one long step (after the deck was asleep) would throw the value far off.
            for (dt = Math.Min(dt, 1); dt > 0; dt -= 0.008f)
            {
                float part = Math.Min(dt, 0.008f);
                speed += ((Target - Value) * stiffness - speed * damping) * part;
                Value += speed * part;
            }
            if (Math.Abs(Target - Value) > 0.002f || Math.Abs(speed) > 0.02f) return true;
            Snap();
            return false;
        }
    }

    // How one key is moving right now.
    sealed class Motion
    {
        public readonly Spring X, Y;
        public readonly Spring Pop = new Spring(0) { Target = 1 }; // appears from nothing
        public readonly Spring Lift = new Spring(0);  // 0 at rest, 1 under the pointer
        public readonly Spring Press = new Spring(0);
        public readonly Spring Slide = new Spring(0); // 0 at its own place on the arc, 1 in the middle of it
        public float Delay;                           // before it pops in
        public float Ripple = -1, Bounce = -1;        // seconds since the click, -1 when idle
        public PointF RippleAt;

        public Motion(PointF at, float delay) { X = new Spring(at.X); Y = new Spring(at.Y); Delay = delay; }
    }

    // The keys, their layout and their movement. Units are 96-dpi pixels.
    sealed class Deck
    {
        public const int Pad = 16, Columns = 4, KeySize = 66, Gap = 8;
        const int Pitch = KeySize + Gap;
        const float ArcEdge = 12 + KeySize / 2f; // from the screen edge to the middle of the end keys
        static readonly SizeF ArrowTab = new SizeF(20, 78);
        const float RippleTime = 0.55f, BounceTime = 0.6f, ShineTime = 1.3f, ShineEvery = 12f;

        readonly Settings settings;
        readonly Dictionary<Quick, Motion> motions = new Dictionary<Quick, Motion>();
        readonly Motion plus;
        float shine = -1.2f; // seconds into the light sweep; negative while waiting

        public bool Animate = true;
        public PointF? Mouse;
        public int Hover = -1, Down = -1;
        public float Clock;

        // Edge arrow
        public SizeF Room = new SizeF(1280, 720); // the free screen area
        public bool Open, Hold;                   // Hold keeps it open, e.g. while the menu shows
        public bool OnArrow, PointerInside;
        readonly Spring fan = new Spring(0), tab = new Spring(0);
        float hoverTime, awayTime, openTime, stay;
        bool ignoreArrow; // after closing with a click, until the pointer leaves the arrow

        readonly Multiverse verse = new Multiverse();
        // The worlds slowly drift together, collide, and are thrown back to their places.
        const float Settle = 0.9f; // the opening animation, before the count starts
        float drift;          // seconds into the drift; negative while waiting
        float scatter;        // 1 right after a collision, fading to 0
        string pictureFrom;   // where the picture beside the arrow was loaded from

        float closeIn = -1; // a short pause after a click, so the send-off can be seen

        bool Arc { get { return settings.Layout == Arrange.Arc; } }
        bool Themed { get { return Arc && settings.Multiverse; } }

        // Where the picture meets the screen edge. It slides out from behind the arrow.
        PointF PictureAt
        {
            get
            {
                float x = -PictureHeight * (1 - Clamp(fan.Value));
                return new PointF(settings.LeftEdge ? x : Size.Width - x, Size.Height / 2);
            }
        }

        // As large as fits between the screen edge and the worlds.
        float PictureHeight { get { return Math.Min(Room.Height * 0.66f, Radius * 0.7f / verse.PictureShape); } }

        // Loads the picture if one was added, removed or replaced. The lightning works without one too.
        void LoadPicture()
        {
            string path = Portrait.Find();
            if (path == pictureFrom) return;
            pictureFrom = path;
            if (verse.Picture != null) { verse.Picture.Dispose(); verse.Picture = null; }
            if (path == null) return;
            try { verse.Picture = Portrait.Load(path); }
            catch (Exception) { verse.Picture = null; } // not a picture that Windows can open
        }

        PointF Where(Quick quick)
        {
            Motion m = MotionOf(Math.Max(0, settings.Buttons.IndexOf(quick)));
            return new PointF(m.X.Value, m.Y.Value - 8);
        }

        public Deck(Settings settings)
        {
            this.settings = settings;
            plus = new Motion(PointF.Empty, 0);
            Restart();
        }

        // Pops everything in again, for the first start and after a change of layout.
        public void Restart()
        {
            motions.Clear();
            Open = false;
            fan.Target = 0;
            fan.Snap();
            for (int i = 0; i < Count; i++)
            {
                Motion m = MotionOf(i);
                PointF home = Home(i);
                m.X.Value = home.X;
                m.Y.Value = home.Y;
                m.Pop.Value = 0;
                m.Delay = 0.15f + i * 0.07f;
            }
        }

        // The buttons plus "+", which goes away when the deck is full.
        public int Count { get { return Math.Min(settings.Buttons.Count + 1, Settings.MaxButtons); } }

        // Keys in one column before the next column starts, to the left of it.
        int Rows
        {
            get
            {
                float height = Room.Height - Pad * 2 - (settings.Placed ? 0 : DeckForm.FromTop);
                return Math.Max(1, Math.Min(Count, (int)((height + Gap) / Pitch)));
            }
        }

        float Radius { get { return Math.Max(60, Math.Min(Room.Height / 2 - ArcEdge, Room.Width * 0.6f)); } }

        // Keys shrink a little when a small screen can't fit them all on the arc.
        float Fit
        {
            get { return !Arc || Count < 2 ? 1 : Math.Min(1, (float)Math.PI * Radius / (Count - 1) / Pitch); }
        }

        SizeF Size
        {
            get
            {
                if (Arc) return new SizeF(Radius + ArcEdge * 2, Room.Height);
                int across = settings.Layout == Arrange.Row ? Columns : (Count + Rows - 1) / Rows;
                int down = settings.Layout == Arrange.Row ? (Count + Columns - 1) / Columns : Rows;
                return new SizeF(Pad * 2 + across * Pitch - Gap, Pad * 2 + down * Pitch - Gap);
            }
        }

        // The part of the deck that needs a window: just the arrow while the arc is closed.
        public RectangleF View
        {
            get
            {
                SizeF size = Size;
                if (!Arc || Fanned) return new RectangleF(PointF.Empty, size);
                return new RectangleF(settings.LeftEdge ? 0 : size.Width - 40, size.Height / 2 - 60, 40, 120);
            }
        }

        bool Fanned
        {
            get
            {
                if (Open || fan.Value > 0.01f) return true;
                for (int i = 0; i < Count; i++) if (MotionOf(i).Pop.Value > 0.01f) return true;
                return false;
            }
        }

        // Where a key rests.
        PointF Home(int index)
        {
            float first = Pad + KeySize / 2f;
            if (settings.Layout == Arrange.Row)
                return new PointF(first + index % Columns * Pitch, first + index / Columns * Pitch);
            if (settings.Layout == Arrange.Column)
                return new PointF(Size.Width - first - index / Rows * Pitch, first + index % Rows * Pitch);
            return OnArc(index, 1);
        }

        // Keys leave the arrow and swing out along the semicircle as "out" goes from 0 to 1.
        PointF OnArc(int index, float amount) { return OnArc(index, amount, 0); }

        // "slide" moves a key along the arc toward its middle.
        PointF OnArc(int index, float amount, float slide)
        {
            double turn = Count < 2 ? 0 : -Math.PI / 2 + Math.PI * index / (Count - 1);
            turn *= Math.Min(amount, 1) * Math.Min(1, 1 - slide);
            float far = Radius * amount - 46 * scatter * (1 - scatter) * 4 * (float)Math.Abs(Math.Sin(index * 2.4 + 1)); // tumble on the way back
            float x = Size.Width - ArcEdge * Math.Min(amount, 1) - far * (float)Math.Cos(turn);
            return new PointF(settings.LeftEdge ? Size.Width - x : x,
                Size.Height / 2 + Math.Min(far, Radius) * (float)Math.Sin(turn));
        }

        // A button's index, Buttons.Count for "+", or -1.
        public int KeyFrom(PointF p)
        {
            if (Arc && !Open) return -1;
            float reach = KeySize * Fit / 2, nearest = float.MaxValue;
            int found = -1;
            for (int i = 0; i < Count; i++)
            {
                PointF c = Resting(i);
                float dx = Math.Abs(p.X - c.X), dy = Math.Abs(p.Y - c.Y);
                if (dx > reach || dy > reach || dx + dy >= nearest) continue;
                nearest = dx + dy;
                found = i;
            }
            return found;
        }

        // Where a key can be clicked: its place, or wherever its world has drifted to.
        PointF Resting(int index)
        {
            return Themed ? OnArc(index, 1, MotionOf(index).Slide.Value) : Home(index);
        }

        // Starts the wait for the next collision again.
        public void RestartDrift() { drift = -Math.Max(0, settings.DriftAfter - Settle); }

        void StepDrift(float dt)
        {
            int n = settings.Buttons.Count;
            scatter = Math.Max(0, scatter - dt / 1.6f);
            bool calm = !Open || closeIn >= 0 || openTime < Settle || n < 2 || !Animate;
            if (!Open || !settings.Collide) RestartDrift();
            // Pointing at any button holds everything still, so it is easy to click.
            else if (!calm && Hover < 0 && !Hold) drift += dt;

            // the slide at which neighbors touch
            double apart = Radius * Math.PI / Math.Max(1, Count - 1);
            float touch = (float)Math.Max(0.06, 1 - Multiverse.WorldRadius * 1.75 * Fit / apart);
            float t = Clamp(drift / settings.DriftTime), pull = t * t * (0.55f + 0.45f * t); // slow at first, then faster
            if (drift >= settings.DriftTime)
            {
                PointF[] at = new PointF[n - 1];
                for (int i = 0; i < at.Length; i++)
                {
                    PointF a = Resting(i), b = Resting(i + 1);
                    at[i] = new PointF((a.X + b.X) / 2, (a.Y + b.Y) / 2 - 8);
                }
                verse.Crash(settings.Buttons, at);
                scatter = 1;
                drift = -settings.DriftAfter - 2.6f; // time to fly back, then wait again
                pull = 0;
            }
            for (int i = 0; i < Count; i++)
            {
                Spring slide = MotionOf(i).Slide;
                slide.Target = i < n ? pull * touch : 0; // "+" stays where it is
                if (drift > 0) slide.Snap();
                else slide.Step(dt, 9 + i * 7 % 5 * 3, 4.2f); // thrown back, each at its own pace
            }
            if (Open && drift > 0) verse.Strain(settings.Buttons, pull);
        }

        public bool ArrowAt(PointF p)
        {
            float fromEdge = settings.LeftEdge ? p.X : Size.Width - p.X;
            return Arc && fromEdge <= ArrowTab.Width + 8 && Math.Abs(p.Y - Size.Height / 2) <= ArrowTab.Height / 2;
        }

        // Inside the semicircle, with a little slack around it.
        public bool Covers(PointF p)
        {
            float x = (settings.LeftEdge ? p.X : Size.Width - p.X) / (Radius + ArcEdge * 2 + 24);
            float y = (p.Y - Size.Height / 2) / (Size.Height / 2 + 40);
            return x > -0.1f && x * x + y * y <= 1;
        }

        // Clears whatever an interrupted collision left behind, so every opening starts fresh.
        void Tidy()
        {
            scatter = 0;
            verse.Tidy();
            for (int i = 0; i < Count; i++)
            {
                Motion m = MotionOf(i);
                m.Slide.Target = m.Pop.Target = m.Lift.Target = m.Press.Target = 0;
                m.Slide.Snap(); m.Pop.Snap(); m.Lift.Snap(); m.Press.Snap();
                m.Ripple = m.Bounce = -1;
            }
        }

        public void SetOpen(bool open)
        {
            if (!Arc || open == Open) return;
            if (open && !Fanned) Tidy();
            Open = open;
            hoverTime = awayTime = openTime = stay = 0;
            RestartDrift();
            closeIn = -1;
            if (open && settings.Multiverse) LoadPicture();
            if (!open) ignoreArrow = OnArrow;
            for (int i = 0; i < Count; i++) MotionOf(i).Delay = open ? i * 0.028f : 0;
        }

        // Opens for a moment even if the pointer is elsewhere, to show what the layout does.
        public void Show(float seconds) { SetOpen(true); stay = seconds; }

        public void ClickArrow()
        {
            // Pointing already opened it, so a click right after that shouldn't close it again.
            if (Open && openTime < 0.8f) return;
            SetOpen(!Open);
        }

        void StepArrow(float dt)
        {
            if (!OnArrow) { hoverTime = 0; ignoreArrow = false; }
            else if (!Open && !ignoreArrow && !Hold && (hoverTime += dt) > 0.12f) SetOpen(true);
            if (!Open) return;
            openTime += dt;
            if (closeIn > 0 && (closeIn -= dt) <= 0) { SetOpen(false); return; }
            stay -= dt;
            awayTime = PointerInside || Hold || stay > 0 ? 0 : awayTime + dt;
            if (awayTime > 0.45f) SetOpen(false);
        }

        Motion MotionOf(int index)
        {
            if (index >= settings.Buttons.Count) return plus;
            Motion m;
            Quick q = settings.Buttons[index];
            if (!motions.TryGetValue(q, out m)) motions[q] = m = new Motion(Home(index), 0);
            return m;
        }

        // An edited button keeps its place instead of popping in again.
        public void Replace(Quick old, Quick made)
        {
            Motion m;
            if (motions.TryGetValue(old, out m)) motions[made] = m;
            verse.Forget(old);
        }

        public void Forget(Quick gone) { motions.Remove(gone); verse.Forget(gone); }

        public void Click(int index)
        {
            if (Arc) { if (Themed && Animate && index < settings.Buttons.Count) { closeIn = 0.42f; verse.Enrage(); } else SetOpen(false); }
            if (!Animate) return;
            Motion m = MotionOf(index);
            m.Ripple = 0;
            m.Bounce = 0;
            m.RippleAt = Mouse.HasValue ? new PointF(Mouse.Value.X - m.X.Value, Mouse.Value.Y - m.Y.Value) : PointF.Empty;
        }

        public float UntilShine { get { return shine < 0 ? -shine : 0; } }

        // Moves everything forward. Returns true while anything is still moving.
        public bool Step(float dt)
        {
            Clock += dt;
            bool moving = false;
            if (Arc) StepArrow(dt);
            if (Themed) StepDrift(dt);
            fan.Target = Arc && Open ? 1 : 0;
            tab.Target = OnArrow || Open ? 1 : 0;
            if (Animate) moving |= fan.Step(dt, 170, 24) | tab.Step(dt, 330, 25);
            else { fan.Snap(); tab.Snap(); }
            if (OnArrow && !Open) moving = true; // waiting to open
            for (int i = 0; i < Count; i++)
            {
                Motion m = MotionOf(i);
                PointF home = Resting(i);
                m.Pop.Target = Arc && !Open ? 0 : 1;
                m.X.Target = home.X;
                m.Y.Target = home.Y;
                m.Press.Target = i == Down && i == Hover ? 1 : 0;
                m.Lift.Target = i == Hover ? 1 : Nearness(home);
                if (!Animate)
                {
                    m.Delay = 0;
                    m.X.Snap(); m.Y.Snap(); m.Pop.Snap(); m.Press.Snap(); m.Lift.Snap();
                    if (Arc) { PointF p = OnArc(i, m.Pop.Value, Themed ? m.Slide.Value : 0); m.X.Value = p.X; m.Y.Value = p.Y; }
                    m.Ripple = m.Bounce = -1;
                    continue;
                }
                if (m.Delay > 0) { m.Delay -= dt; moving = true; }
                else moving |= m.Pop.Step(dt, Arc ? 150 : 260, Arc ? (Open ? 18 : 26) : 19);
                if (Arc) { PointF p = OnArc(i, m.Pop.Value, Themed ? m.Slide.Value : 0); m.X.Value = p.X; m.Y.Value = p.Y; }
                else moving |= m.X.Step(dt, 210, 22) | m.Y.Step(dt, 210, 22);
                moving |= m.Lift.Step(dt, 330, 25) | m.Press.Step(dt, 900, 42);
                if (m.Ripple >= 0) { m.Ripple = m.Ripple + dt > RippleTime ? -1 : m.Ripple + dt; moving = true; }
                if (m.Bounce >= 0) { m.Bounce = m.Bounce + dt > BounceTime ? -1 : m.Bounce + dt; moving = true; }
            }
            if (Themed && Fanned)
            {
                verse.Step(Animate ? dt : 0, settings.Buttons,
                    Hover >= 0 && Hover < settings.Buttons.Count ? settings.Buttons[Hover] : null,
                    Where, Animate && Open && openTime > 0.9f && closeIn < 0);
                if (Animate) moving = true;
            }
            if (!Animate) return OnArrow && !Open;
            shine += dt;
            if (shine > ShineTime) shine = -ShineEvery;
            return moving || shine >= 0 || Hover >= 0;
        }

        // Keys beside the pointer rise a little too.
        float Nearness(PointF c)
        {
            if (Hover < 0 || !Mouse.HasValue) return 0;
            float dx = Mouse.Value.X - c.X, dy = Mouse.Value.Y - c.Y;
            return Math.Max(0, 1 - (float)Math.Sqrt(dx * dx + dy * dy) / 125) * 0.45f;
        }

        // ------------------------------------------------------------- drawing

        public Bitmap Draw(float scale)
        {
            RectangleF view = View;
            Bitmap bmp = new Bitmap((int)Math.Ceiling(view.Width * scale), (int)Math.Ceiling(view.Height * scale),
                PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.ScaleTransform(scale, scale);
                g.TranslateTransform(-view.X, -view.Y);
                if (Themed) DrawSpace(g, scale);
                else if (Arc) DrawBackdrop(g);
                worldScale = scale;
                for (int i = 0; i < Count; i++) if (i != Hover) DrawKey(g, i);
                if (Hover >= 0 && Hover < Count) DrawKey(g, Hover); // on top of its neighbors
                if (Themed) { verse.DrawCrash(g); verse.DrawSparks(g); }
                if (Arc) DrawArrow(g);
            }
            return bmp;
        }

        float worldScale = 1;

        void DrawSpace(Graphics g, float scale)
        {
            float t = Clamp(fan.Value);
            if (t < 0.01f) return;
            SizeF size = Size;
            if (settings.Space) DrawSky(g, scale, size, t);
            else
                // As good as invisible, but it lets a click between the worlds close the arc.
                using (Brush glass = new SolidBrush(Color.FromArgb(1, 0, 0, 0)))
                    g.FillEllipse(glass, (settings.LeftEdge ? 0 : size.Width) - size.Width * t, size.Height / 2 - (size.Height / 2 + 24) * t,
                        size.Width * 2 * t, (size.Height + 48) * t);
            verse.DrawSource(g, PictureAt, PictureHeight, settings.LeftEdge ? -1 : 1, Clock, Where, settings.Space);
        }

        void DrawSky(Graphics g, float scale, SizeF size, float t)
        {
            GraphicsState state = g.Save();
            // the picture is mirrored for the left edge
            g.TranslateTransform(settings.LeftEdge ? 0 : size.Width, size.Height / 2);
            if (settings.LeftEdge) g.ScaleTransform(-1, 1);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            if (t < 0.999f) // a round opening that widens from the middle of the screen edge
                using (GraphicsPath opening = new GraphicsPath())
                {
                    float rx = size.Width * t, ry = (size.Height / 2 + 30) * t;
                    opening.AddEllipse(-rx, -ry, rx * 2, ry * 2);
                    g.SetClip(opening, CombineMode.Intersect);
                }
            g.DrawImage(verse.Space(size, scale), -size.Width, -size.Height / 2, size.Width, size.Height);
            g.Restore(state);
            if (t > 0.95f) Multiverse.Twinkle(g, size, settings.LeftEdge, Clock);
            float track = Radius * t, cx = settings.LeftEdge ? ArcEdge : size.Width - ArcEdge;
            using (Pen orbit = new Pen(Color.FromArgb((int)(60 * t), 200, 190, 255), 1.2f))
            {
                orbit.DashPattern = new float[] { 3, 6 };
                g.DrawEllipse(orbit, cx - track, size.Height / 2 - 8 - track, track * 2, track * 2);
            }
        }

        void DrawWorldKey(Graphics g, Quick quick, Motion m, float lift)
        {
            GraphicsState state = g.Save();
            g.TranslateTransform(0, -8);
            if (m.Ripple >= 0) // a portal opens around the chosen world
                for (int i = 0; i < 2; i++)
                {
                    float t = Clamp(m.Ripple / RippleTime * 1.25f - i * 0.25f), radius = Multiverse.WorldRadius * (1 + 1.1f * t);
                    if (t <= 0) continue;
                    using (Pen ring = new Pen(Color.FromArgb((int)(255 * (1 - t)), 200, 240, 255), 4 * (1 - t) + 1))
                        g.DrawEllipse(ring, -radius, -radius, radius * 2, radius * 2);
                }
            if (quick == null)
            {
                g.RotateTransform(Animate ? Clock * 24 % 360 : 0);
                using (Brush plate = new SolidBrush(Color.FromArgb(150, 14, 16, 34))) g.FillEllipse(plate, -23, -23, 46, 46);
                using (Pen gate = new Pen(Color.FromArgb(150 + (int)(105 * lift), Look.Plain), 2f))
                {
                    gate.DashPattern = new float[] { 4, 3 };
                    g.DrawEllipse(gate, -21, -21, 42, 42);
                }
                g.Restore(state);
                state = g.Save();
                g.TranslateTransform(0, -8);
                DrawPlus(g, lift);
                g.Restore(state);
                Look.Outlined(g, "New world", "Segoe UI", 11.5f, -42, 22, 84);
                return;
            }
            verse.DrawWorld(g, quick, worldScale, Clock);
            Image icon = quick.IsWeb ? null : Look.IconFor(quick.Target);
            if (icon != null) g.DrawImage(icon, -13, -13, 26, 26);
            else if (!quick.IsWeb && Look.IsFolder(quick.Target))
            {
                g.ScaleTransform(0.8f, 0.8f);
                using (Brush shade = new SolidBrush(Color.FromArgb(120, 8, 8, 22))) g.FillEllipse(shade, -22, -21, 44, 42);
                Look.DrawFolder(g, 1, Look.Colors[quick.Color][0], Look.Colors[quick.Color][1]);
            }
            else Look.Outlined(g, Look.Initials(quick.Name), "Segoe UI Semibold", 21, -33, -15, 66);
            g.Restore(state);
            Look.Outlined(g, quick.Name, "Segoe UI", 11.5f, -42, 22, 84);
        }

        // A dark half disc behind the fanned-out keys. Clicking it closes the arc.
        void DrawBackdrop(Graphics g)
        {
            float t = Clamp(fan.Value);
            if (t < 0.01f) return;
            float rx = (Radius + ArcEdge * 2 - 4) * t, ry = (Room.Height / 2 + 24) * t;
            float x = settings.LeftEdge ? 0 : Size.Width, y = Size.Height / 2;
            using (Brush dark = new SolidBrush(Color.FromArgb((int)(150 * t), 13, 16, 27)))
                g.FillEllipse(dark, x - rx, y - ry, rx * 2, ry * 2);
            using (Pen rim = new Pen(Color.FromArgb((int)(80 * t), 150, 180, 255), 1.4f))
                g.DrawEllipse(rim, x - rx, y - ry, rx * 2, ry * 2);
            // a thin track that the keys sit on
            float track = Radius * t, cx = settings.LeftEdge ? ArcEdge : Size.Width - ArcEdge;
            using (Pen line = new Pen(Color.FromArgb((int)(46 * t), 255, 255, 255), 1.4f))
                g.DrawEllipse(line, cx - track, y - track, track * 2, track * 2);
        }

        // The tab at the screen edge. Its arrow points inward, and back out once the arc is open.
        void DrawArrow(Graphics g)
        {
            float t = Clamp(tab.Value), wide = ArrowTab.Width + 7 * t, tall = ArrowTab.Height, side = settings.LeftEdge ? -1 : 1;
            Color a = Look.Colors[0][0], b = Look.Colors[3][0];
            GraphicsState state = g.Save();
            g.TranslateTransform(settings.LeftEdge ? 0 : Size.Width, Size.Height / 2);
            g.ScaleTransform(side, 1);
            // half of this shape is past the screen edge, which leaves a tab with round corners
            RectangleF r = new RectangleF(-wide, -tall / 2, wide * 2, tall);
            for (int i = 3; i >= 1; i--)
                using (GraphicsPath halo = Look.Rounded(RectangleF.Inflate(r, i * 2, i * 2), 11 + i * 2))
                using (Brush glow = new SolidBrush(Look.Mix(Color.FromArgb(16, 0, 0, 0), Color.FromArgb(40, a), t)))
                    g.FillPath(glow, halo);
            using (GraphicsPath body = Look.Rounded(r, 11))
            using (Brush fill = new SolidBrush(Color.FromArgb(225, 30, 36, 54)))
            using (LinearGradientBrush edge = new LinearGradientBrush(RectangleF.Inflate(r, 2, 2),
                Color.FromArgb(150 + (int)(105 * t), a), Color.FromArgb(150 + (int)(105 * t), b), 90f))
            using (Pen rim = new Pen(edge, 1.6f))
            {
                g.FillPath(fill, body);
                g.DrawPath(rim, body);
            }
            // every so often the arrow nudges inward as a reminder
            float nudge = shine >= 0 && !Open ? 3 * (float)Math.Abs(Math.Sin(shine / ShineTime * Math.PI * 2)) : 0;
            float flip = 1 - 2 * Clamp(fan.Value), mid = -wide / 2 - nudge;
            using (Pen arrow = new Pen(Color.White, 2.6f))
            {
                arrow.StartCap = arrow.EndCap = LineCap.Round;
                arrow.LineJoin = LineJoin.Round;
                g.DrawLines(arrow, new PointF[] { new PointF(mid + 3 * flip, -8), new PointF(mid - 3 * flip, 0), new PointF(mid + 3 * flip, 8) });
            }
            g.Restore(state);
        }

        void DrawKey(Graphics g, int index)
        {
            Motion m = MotionOf(index);
            float size = Fit * m.Pop.Value * (1 + 0.11f * m.Lift.Value) * (1 - 0.09f * m.Press.Value);
            if (m.Delay > 0 || size < 0.02f) return;
            Quick quick = index < settings.Buttons.Count ? settings.Buttons[index] : null;
            Color a = quick == null ? Look.Plain : Look.Colors[quick.Color][0];
            Color b = quick == null ? Look.Plain : Look.Colors[quick.Color][1];
            float lift = Clamp(m.Lift.Value), half = KeySize / 2f;
            RectangleF r = new RectangleF(-half, -half, KeySize, KeySize);

            GraphicsState state = g.Save();
            g.TranslateTransform(m.X.Value, m.Y.Value);
            g.ScaleTransform(size, size);

            if (Themed) { DrawWorldKey(g, quick, m, lift); g.Restore(state); return; }

            // colored glow around the key
            for (int i = 4; i >= 1; i--)
                using (GraphicsPath halo = Look.Rounded(RectangleF.Inflate(r, i * 1.9f, i * 1.9f), 15 + i * 1.9f))
                using (Brush brush = new SolidBrush(Look.Mix(Color.FromArgb(14, 0, 0, 0), Color.FromArgb(36, a), lift)))
                    g.FillPath(brush, halo);

            using (GraphicsPath body = Look.Rounded(r, 15))
            {
                using (Brush fill = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1),
                    Color.FromArgb(240, 47, 54, 77), Color.FromArgb(240, 19, 22, 34), 65f))
                    g.FillPath(fill, body);

                GraphicsState clip = g.Save();
                g.SetClip(body, CombineMode.Intersect);
                Look.Spot(g, new PointF(0, half + 6), 46, Color.FromArgb((int)(70 + 70 * lift), b));
                if (Mouse.HasValue && Hover >= 0 && lift > 0.02f) // light follows the pointer
                    Look.Spot(g, new PointF((Mouse.Value.X - m.X.Value) / size, (Mouse.Value.Y - m.Y.Value) / size),
                        44, Color.FromArgb((int)(95 * lift), a));
                if (m.Ripple >= 0)
                {
                    float t = m.Ripple / RippleTime, radius = 8 + 88 * (1 - (1 - t) * (1 - t));
                    using (Brush wave = new SolidBrush(Color.FromArgb((int)(120 * (1 - t)), a)))
                        g.FillEllipse(wave, m.RippleAt.X - radius, m.RippleAt.Y - radius, radius * 2, radius * 2);
                }
                if (shine >= 0 && !Arc) DrawShine(g, m);
                g.Restore(clip);

                // rim: a quiet line at rest, a circling two-color light when lifted
                using (Pen rim = new Pen(Color.FromArgb(56, 255, 255, 255), 1f)) g.DrawPath(rim, body);
                if (lift > 0.02f)
                    using (LinearGradientBrush sweep = new LinearGradientBrush(RectangleF.Inflate(r, 4, 4),
                        Color.FromArgb((int)(255 * lift), a), Color.FromArgb((int)(40 * lift), b),
                        Animate ? Clock * 200 % 360 : 45f))
                    using (Pen rim = new Pen(sweep, 2f)) g.DrawPath(rim, body);
            }

            if (quick == null) DrawPlus(g, lift);
            else DrawContent(g, quick, m, a, b);
            g.Restore(state);
        }

        void DrawContent(Graphics g, Quick quick, Motion m, Color a, Color b)
        {
            float up = 0;
            if (m.Bounce >= 0) // two hops, the second one smaller
            {
                float t = m.Bounce / BounceTime;
                up = t < 0.6f ? 7 * (float)Math.Sin(Math.PI * t / 0.6) : 3 * (float)Math.Sin(Math.PI * (t - 0.6) / 0.4);
            }
            RectangleF art = new RectangleF(-20, -26 - up, 40, 34);
            Image icon = quick.IsWeb ? null : Look.IconFor(quick.Target);
            if (icon != null) g.DrawImage(icon, -15, -25 - up, 30, 30);
            else if (!quick.IsWeb && Look.IsFolder(quick.Target)) Look.DrawFolder(g, -9 - up, a, b);
            else
                using (Brush ink = new LinearGradientBrush(art, Look.Mix(a, Color.White, 0.25f), b, 50f))
                    Look.Text(g, Look.Initials(quick.Name), "Segoe UI Semibold", 25, ink, -33, -28 - up, 66);
            using (Brush ink = new SolidBrush(Color.FromArgb(240, 243, 250)))
                Look.Text(g, quick.Name, "Segoe UI", 11, ink, -31, 11, 62);
        }

        static void DrawPlus(Graphics g, float lift)
        {
            GraphicsState state = g.Save();
            g.RotateTransform(90 * Clamp((lift - 0.45f) / 0.55f)); // turns only when the pointer is on it
            using (Pen pen = new Pen(Color.FromArgb(170 + (int)(85 * lift), Look.Plain), 2.6f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                float arm = 9 + 2 * lift;
                g.DrawLine(pen, -arm, 0, arm, 0);
                g.DrawLine(pen, 0, -arm, 0, arm);
            }
            g.Restore(state);
        }

        // A band of light that crosses the whole deck diagonally.
        void DrawShine(Graphics g, Motion m)
        {
            float t = shine / ShineTime, reach = Size.Width + Size.Height;
            float x = -80 + (reach + 160) * t - m.X.Value - m.Y.Value * 0.5f;
            if (x < -90 || x > 90) return;
            GraphicsState state = g.Save();
            g.TranslateTransform(x, 0);
            g.RotateTransform(26);
            RectangleF band = new RectangleF(-22, -70, 44, 140);
            using (LinearGradientBrush light = new LinearGradientBrush(band, Color.Transparent, Color.Transparent, 0f))
            {
                ColorBlend blend = new ColorBlend();
                blend.Positions = new float[] { 0, 0.5f, 1 };
                blend.Colors = new Color[] { Color.FromArgb(0, Color.White), Color.FromArgb(66, Color.White), Color.FromArgb(0, Color.White) };
                light.InterpolationColors = blend;
                g.FillRectangle(light, band);
            }
            g.Restore(state);
        }

        static float Clamp(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    }

    // An optional picture beside the arrow, supplied by the user, with its background cleared.
    static class Portrait
    {
        // character.png or character.jpg next to the program, or null. Only that name, so that the deck
        // never shows some other picture from the same folder.
        public static string Find()
        {
            foreach (string name in new string[] { "character.png", "character.jpg", "character.jpeg" })
            {
                string path = Path.Combine(Application.StartupPath, name);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        // Throws if the file isn't a picture.
        public static Bitmap Load(string path)
        {
            const int Tallest = 900;
            Bitmap picture;
            using (MemoryStream copy = new MemoryStream(File.ReadAllBytes(path))) // so the file isn't kept locked
            using (Image original = Image.FromStream(copy))
            {
                float shrink = Math.Min(1, (float)Tallest / Math.Max(original.Height, original.Width));
                picture = new Bitmap(Math.Max(1, (int)(original.Width * shrink)), Math.Max(1, (int)(original.Height * shrink)),
                    PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(picture))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(original, new Rectangle(0, 0, picture.Width, picture.Height));
                }
            }
            int w = picture.Width, h = picture.Height;
            int[] p = new int[w * h];
            BitmapData data = picture.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            Marshal.Copy(data.Scan0, p, 0, p.Length);
            if (!HasClearEdge(p, w, h)) ClearBackground(p, w, h);
            Marshal.Copy(p, 0, data.Scan0, p.Length);
            picture.UnlockBits(data);
            return picture;
        }

        static bool HasClearEdge(int[] p, int w, int h)
        {
            int clear = 0;
            for (int x = 0; x < w; x++) if ((p[x] >> 24 & 255) < 128) clear++;
            for (int y = 0; y < h; y++) if ((p[y * w] >> 24 & 255) < 128) clear++;
            return clear > (w + h) / 10;
        }

        // Clears what is joined to the border and close to its usual color, then softens the picture's
        // own top, bottom and left edges. The right edge meets the edge of the screen and stays sharp.
        static void ClearBackground(int[] p, int w, int h)
        {
            List<int> red = new List<int>(), green = new List<int>(), blue = new List<int>();
            for (int x = 0; x < w; x++) Sample(p[x], red, green, blue);
            for (int y = 0; y < h; y++) Sample(p[y * w], red, green, blue);
            int r0 = Middle(red), g0 = Middle(green), b0 = Middle(blue);
            const int Near = 26, Far = 74, Solid = 34;
            float soft = Math.Min(w, h) * 0.16f;

            // A figure that runs off the right side: keep everything to the right of its outline,
            // so dark shadows inside it don't turn into holes.
            int touching = 0;
            for (int y = 0; y < h; y++) if (Distance(p[y * w + w - 1], r0, g0, b0) >= Solid) touching++;
            if (touching > h * 0.12f)
            {
                float[] outline = Outline(p, w, h, r0, g0, b0, Solid);
                float fade = w * 0.045f;
                for (int i = 0; i < p.Length; i++)
                {
                    int x = i % w, y = i / w;
                    float a = Smooth((x - outline[y]) / fade) * Smooth(x / soft) * Smooth(y / soft) * Smooth((h - 1 - y) / soft);
                    p[i] = (int)(255 * a) << 24 | p[i] & 0xFFFFFF;
                }
                return;
            }

            int[] queue = new int[w * h];
            bool[] seen = new bool[w * h];
            int head = 0, tail = 0;
            for (int i = 0; i < p.Length; i++)
            {
                int x = i % w, y = i / w;
                if ((x == 0 || x == w - 1 || y == 0 || y == h - 1) && Distance(p[i], r0, g0, b0) < Far) { seen[i] = true; queue[tail++] = i; }
            }
            while (head < tail)
            {
                int i = queue[head++], x = i % w;
                for (int side = 0; side < 4; side++)
                {
                    int next = side == 0 ? i - w : side == 1 ? i + w : side == 2 ? i - 1 : i + 1;
                    if (next < 0 || next >= p.Length || side == 2 && x == 0 || side == 3 && x == w - 1 || seen[next]) continue;
                    if (Distance(p[next], r0, g0, b0) >= Far) continue;
                    seen[next] = true;
                    queue[tail++] = next;
                }
            }
            for (int i = 0; i < p.Length; i++)
            {
                int x = i % w, y = i / w;
                float a = seen[i] ? Smooth((Distance(p[i], r0, g0, b0) - Near) / (float)(Far - Near)) : 1;
                a *= Smooth(x / soft) * Smooth(y / soft) * Smooth((h - 1 - y) / soft);
                p[i] = (int)(255 * a) << 24 | p[i] & 0xFFFFFF;
            }
        }

        // For each row, where the figure starts, smoothed so the outline isn't ragged.
        static float[] Outline(int[] p, int w, int h, int r, int g, int b, int solid)
        {
            float[] start = new float[h], smooth = new float[h];
            for (int y = 0; y < h; y++)
            {
                int run = 0, x = 0;
                for (; x < w && run < 5; x++) run = Distance(p[y * w + x], r, g, b) >= solid ? run + 1 : 0;
                start[y] = run == 5 ? x - 5 : w;
            }
            int reach = Math.Max(2, h / 28);
            for (int pass = 0; pass < 2; pass++)
            {
                for (int y = 0; y < h; y++)
                {
                    List<float> near = new List<float>();
                    for (int k = Math.Max(0, y - reach); k <= Math.Min(h - 1, y + reach); k++) near.Add(start[k]);
                    near.Sort();
                    float sum = 0;
                    int from = near.Count / 4, to = near.Count - from; // average without the odd ones out
                    for (int k = from; k < to; k++) sum += near[k];
                    smooth[y] = sum / (to - from);
                }
                Array.Copy(smooth, start, h);
            }
            return start;
        }

        static void Sample(int c, List<int> r, List<int> g, List<int> b) { r.Add(c >> 16 & 255); g.Add(c >> 8 & 255); b.Add(c & 255); }
        static int Middle(List<int> values) { values.Sort(); return values[values.Count / 2]; }
        static int Distance(int c, int r, int g, int b)
        {
            return Math.Max(Math.Abs((c >> 16 & 255) - r), Math.Max(Math.Abs((c >> 8 & 255) - g), Math.Abs((c & 255) - b)));
        }
        static float Smooth(float t) { t = Math.Max(0, Math.Min(1, t)); return t * t * (3 - 2 * t); }
    }

    // ---------------------------------------------------------------- multiverse

    // The semicircle's theme: every button is a different Earth. Green lightning keeps striking them,
    // and they drift together and collide. They always heal, and pointing at one raises its shield.
    sealed class Multiverse
    {
        const int MapW = 256, MapH = 128;
        public const float WorldRadius = 28;

        sealed class World
        {
            public int[] Map;      // surface colors; the top byte is how much the spot glows by itself
            public byte[] Faults;  // where cracks open first
            public float Spin, Damage, Shake, Shield;
            public int[] Pixels;
            public Bitmap Image;
        }

        struct Spark { public float X, Y, Vx, Vy, Life, Rock; public Color Color; } // Rock: size of a tumbling chunk, or 0

        // deep sea, shallow sea, lowland, highland, poles; cloud cover; sea glow
        static readonly int[][] Climates =
        {
            new int[] { 0x0B2E6B, 0x2F86C9, 0x3F8F4A, 0xB9A36B, 0xF4F9FF, 90, 0 },   // the blue one
            new int[] { 0x064B48, 0x18A08A, 0x1F6B35, 0x8BD36A, 0xD8FFE9, 60, 0 },   // jungle
            new int[] { 0x8A4B1E, 0xC98644, 0xE3B36B, 0xF6DFA8, 0xFFF1D6, 25, 0 },   // desert
            new int[] { 0x2A1259, 0x6D3BC4, 0xB05FD8, 0xF5B4F0, 0xFFE6FF, 45, 40 },  // crystal
            new int[] { 0xFF7A1A, 0xFFC04A, 0x3A1B1B, 0x6E3A30, 0x54302C, 0, 235 },  // fire
            new int[] { 0x4F8A10, 0xB6E33A, 0x3B4A22, 0x7F8F4A, 0xE9FFC0, 70, 110 }, // toxic
            new int[] { 0x3F74B8, 0x8CC6EE, 0xC9E6F7, 0xFFFFFF, 0xFFFFFF, 50, 0 },   // ice
            new int[] { 0x20242E, 0x3D4657, 0x6F7C92, 0xFFC76B, 0xAAB6CC, 0, 30 }    // machine
        };

        readonly Dictionary<Quick, World> worlds = new Dictionary<Quick, World>();
        readonly List<Spark> sparks = new List<Spark>();
        readonly Random random = new Random();

        // shape of a lit, tilted sphere, worked out once per size
        int side;
        short[] atU, atV, light, rim;
        byte[] cover;

        Quick target;
        float phase = -1.2f;     // negative: waiting; 0 to 1: charging; 1 to 1.5: firing
        float anger;
        float flash;             // fades after a collision
        PointF[] impacts = new PointF[0];

        bool struck;             // the current bolt has already hit

        public Bitmap Picture; // the user's own, or null

        // Width divided by height. Without a picture, the lightning starts from a similar spot.
        public float PictureShape { get { return Picture == null ? 0.66f : (float)Picture.Width / Picture.Height; } }

        const float Charge = 0.85f, Fire = 0.45f;

        public void Forget(Quick quick)
        {
            World w;
            if (!worlds.TryGetValue(quick, out w)) return;
            if (w.Image != null) w.Image.Dispose();
            worlds.Remove(quick);
        }

        public void Tidy()
        {
            sparks.Clear();
            flash = anger = 0;
            foreach (World w in worlds.Values) w.Damage = w.Shake = w.Shield = 0;
            Rest();
        }

        public void Enrage() { anger = 1; }

        public void Rest() { target = null; phase = -0.9f; }

        float ChargeLevel { get { return phase <= 0 || target == null ? 0 : Math.Min(1, phase / Charge); } }
        bool Firing { get { return target != null && phase >= Charge; } }

        // ------------------------------------------------------------ movement

        public void Step(float dt, List<Quick> quicks, Quick guarded, Func<Quick, PointF> where, bool ready)
        {
            anger = Math.Max(0, anger - dt * 0.9f);
            flash = Math.Max(0, flash - dt * 1.1f);
            foreach (Quick q in quicks)
            {
                World w = WorldOf(q);
                w.Spin += dt * 13;
                w.Damage = Math.Max(0, w.Damage - dt * (q == guarded ? 0.9f : 0.13f));
                w.Shake = Math.Max(0, w.Shake - dt * 2.2f);
                w.Shield += ((q == guarded ? 1 : 0) - w.Shield) * Math.Min(1, dt * 9);
            }
            for (int i = sparks.Count - 1; i >= 0; i--)
            {
                Spark s = sparks[i];
                s.X += s.Vx * dt;
                s.Y += s.Vy * dt;
                s.Life -= dt * 1.7f;
                if (s.Life <= 0) sparks.RemoveAt(i); else sparks[i] = s;
            }

            if (target != null && !quicks.Contains(target)) target = null;
            if (!ready || quicks.Count == 0) { Rest(); }
            else
            {
                phase += dt;
                if (phase >= 0 && target == null)
                {
                    target = quicks[random.Next(quicks.Count)];
                    phase = 0;
                    struck = false;
                }
                if (Firing && !struck) { struck = true; Strike(target, target == guarded, where(target)); }
                if (phase >= Charge + Fire) { target = null; phase = -0.35f - (float)random.NextDouble() * 0.7f; }
            }
        }

        // How close the worlds are to each other: they heat up and tremble as they near.
        public void Strain(List<Quick> quicks, float closeness)
        {
            float heat = Math.Max(0, (closeness - 0.55f) / 0.45f);
            if (heat <= 0) return;
            foreach (Quick q in quicks)
            {
                World w = WorldOf(q);
                w.Damage = Math.Max(w.Damage, heat * heat * 0.6f);
                w.Shake = Math.Max(w.Shake, heat * heat * 0.35f);
            }
        }

        // The worlds hit each other at these points.
        public void Crash(List<Quick> quicks, PointF[] at)
        {
            impacts = at;
            flash = 1;
            anger = 1;
            foreach (Quick q in quicks) { World w = WorldOf(q); w.Damage = 1; w.Shake = 1; }
            for (int k = 0; k < at.Length; k++)
                for (int i = 0; i < 20 && sparks.Count < 260; i++)
                {
                    double a = random.NextDouble() * Math.PI * 2;
                    bool rock = i % 3 == 0;
                    float speed = (rock ? 30 : 70) + (float)random.NextDouble() * (rock ? 90 : 190);
                    Color dust = Look.Mix(Look.Colors[quicks[k].Color][i % 2], Color.FromArgb(90, 60, 50), 0.35f);
                    sparks.Add(new Spark { X = at[k].X, Y = at[k].Y, Vx = (float)Math.Cos(a) * speed, Vy = (float)Math.Sin(a) * speed,
                        Life = (rock ? 1.6f : 0.7f) + (float)random.NextDouble() * 0.8f, Rock = rock ? 3 + (float)random.NextDouble() * 5 : 0,
                        Color = rock ? dust : i % 2 == 0 ? Color.FromArgb(255, 240, 190) : Color.FromArgb(255, 150, 60) });
                }
        }

        // Shock waves and the burst of light, above the worlds.
        public void DrawCrash(Graphics g)
        {
            if (flash <= 0) return;
            float t = 1 - flash;
            foreach (PointF p in impacts)
            {
                if (flash > 0.45f) Look.Spot(g, p, 30 + 90 * t, Color.FromArgb((int)(255 * (flash - 0.45f) / 0.55f), 255, 246, 214));
                float radius = 12 + 150 * (1 - flash * flash);
                using (Pen wave = new Pen(Color.FromArgb((int)(190 * flash * flash), 170, 255, 200), 1 + 5 * flash))
                    g.DrawEllipse(wave, p.X - radius, p.Y - radius, radius * 2, radius * 2);
            }
        }

        void Strike(Quick quick, bool blocked, PointF at)
        {
            World w = WorldOf(quick);
            if (blocked) anger = 1;
            else { w.Damage = Math.Min(1, w.Damage + 0.62f); w.Shake = 1; }
            for (int i = 0; i < 16 && sparks.Count < 90; i++)
            {
                double a = random.NextDouble() * Math.PI * 2;
                float speed = 40 + (float)random.NextDouble() * 110;
                Color c = blocked ? Color.FromArgb(150, 225, 255) : i % 3 == 0 ? Color.FromArgb(232, 255, 220) : Color.FromArgb(70, 255, 120);
                sparks.Add(new Spark { X = at.X, Y = at.Y, Vx = (float)Math.Cos(a) * speed, Vy = (float)Math.Sin(a) * speed,
                    Life = 0.6f + (float)random.NextDouble() * 0.5f, Color = c });
            }
        }

        // -------------------------------------------------------------- worlds

        World WorldOf(Quick quick)
        {
            World w;
            if (worlds.TryGetValue(quick, out w)) return w;
            int seed = 17;
            foreach (char c in quick.Name + quick.Target) seed = (seed * 31 + c) & 0xFFFF;
            worlds[quick] = w = MakeWorld(Climates[quick.Color % Climates.Length], seed);
            w.Spin = seed % MapW;
            return w;
        }

        static World MakeWorld(int[] climate, int seed)
        {
            World w = new World { Map = new int[MapW * MapH], Faults = new byte[MapW * MapH] };
            float off = seed % 997;
            for (int y = 0; y < MapH; y++)
            {
                double lat = ((y + 0.5) / MapH - 0.5) * Math.PI;
                float py = (float)Math.Sin(lat), ring = (float)Math.Cos(lat);
                for (int x = 0; x < MapW; x++)
                {
                    double lon = x * 2 * Math.PI / MapW;
                    float px = ring * (float)Math.Cos(lon), pz = ring * (float)Math.Sin(lon);
                    float land = Fractal(px * 1.6f + off, py * 1.6f, pz * 1.6f, 5);
                    int color, glow = 0;
                    if (land < 0.5f)
                    {
                        float d = land / 0.5f;
                        color = Blend(climate[0], climate[1], d * d * d * d);
                        glow = climate[6];
                    }
                    else color = Blend(climate[2], climate[3], Math.Min(1, (land - 0.5f) * 5));
                    float pole = Math.Abs(py) + (land - 0.5f) * 0.5f;
                    if (pole > 0.84f) { color = Blend(color, climate[4], Math.Min(1, (pole - 0.84f) * 14)); glow /= 3; }
                    if (climate[5] > 0)
                    {
                        float cloud = Fractal(px * 2.3f + off + 50, py * 3.4f, pz * 2.3f, 4) - 0.52f;
                        if (cloud > 0) { color = Blend(color, 0xFFFFFF, Math.Min(1, cloud * 7) * climate[5] / 100f); glow /= 2; }
                    }
                    w.Map[y * MapW + x] = glow << 24 | color;
                    float fault = Math.Abs(Fractal(px * 2.4f + off + 90, py * 2.4f, pz * 2.4f, 2) - 0.5f);
                    w.Faults[y * MapW + x] = (byte)Math.Max(0, 255 - fault * 2600);
                }
            }
            return w;
        }

        static int Blend(int a, int b, float t)
        {
            int k = (int)(t * 256);
            int r = (a >> 16 & 255) + (((b >> 16 & 255) - (a >> 16 & 255)) * k >> 8);
            int g = (a >> 8 & 255) + (((b >> 8 & 255) - (a >> 8 & 255)) * k >> 8);
            return r << 16 | g << 8 | (a & 255) + (((b & 255) - (a & 255)) * k >> 8);
        }

        // Smooth 3-D noise, 0 to 1. Three dimensions, so the map wraps around without a seam.
        static float Fractal(float x, float y, float z, int octaves)
        {
            float sum = 0, size = 0.5f, total = 0;
            for (int i = 0; i < octaves; i++)
            {
                sum += Noise(x, y, z) * size;
                total += size;
                size *= 0.5f;
                x = x * 2 + 11; y = y * 2 + 5; z = z * 2 + 7;
            }
            float v = sum / total;
            return Math.Max(0, Math.Min(1, (v - 0.5f) * 1.7f + 0.5f));
        }

        static float Noise(float x, float y, float z)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), iz = (int)Math.Floor(z);
            float fx = x - ix, fy = y - iy, fz = z - iz;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
            float a = Mix(Mix(Grain(ix, iy, iz), Grain(ix + 1, iy, iz), fx), Mix(Grain(ix, iy + 1, iz), Grain(ix + 1, iy + 1, iz), fx), fy);
            float b = Mix(Mix(Grain(ix, iy, iz + 1), Grain(ix + 1, iy, iz + 1), fx), Mix(Grain(ix, iy + 1, iz + 1), Grain(ix + 1, iy + 1, iz + 1), fx), fy);
            return Mix(a, b, fz);
        }

        static float Mix(float a, float b, float t) { return a + (b - a) * t; }

        static float Grain(int x, int y, int z)
        {
            unchecked
            {
                int n = x * 374761393 + y * 668265263 + z * 1274126177;
                n = (n ^ (n >> 13)) * 1274126177;
                return ((n ^ (n >> 16)) & 0xFFFF) / 65535f;
            }
        }

        void ShapeSphere(int size)
        {
            if (size == side) return;
            side = size;
            int n = size * size;
            atU = new short[n]; atV = new short[n]; light = new short[n]; rim = new short[n]; cover = new byte[n];
            float r = size / 2f - 1;
            double tilt = 0.38, ct = Math.Cos(tilt), st = Math.Sin(tilt);
            for (int py = 0; py < size; py++)
                for (int px = 0; px < size; px++)
                {
                    int i = py * size + px;
                    double x = (px + 0.5 - size / 2.0) / r, y = (py + 0.5 - size / 2.0) / r, d = Math.Sqrt(x * x + y * y);
                    cover[i] = (byte)(255 * Math.Max(0, Math.Min(1, (1 - d) * r + 0.5)));
                    if (cover[i] == 0) continue;
                    if (d > 0.999) { x *= 0.999 / d; y *= 0.999 / d; }
                    double z = Math.Sqrt(1 - x * x - y * y);
                    double tx = x * ct + y * st, ty = y * ct - x * st;
                    atU[i] = (short)(Math.Atan2(tx, z) / (2 * Math.PI) * MapW + MapW);
                    atV[i] = (short)Math.Min(MapH - 1, (Math.Asin(Math.Max(-1, Math.Min(1, ty))) / Math.PI + 0.5) * MapH);
                    double lit = Math.Max(0, -0.52 * x - 0.5 * y + 0.69 * z);
                    light[i] = (short)(26 + 250 * lit);
                    rim[i] = (short)(210 * Math.Pow(1 - z, 2.6) * (0.35 + lit));
                }
            foreach (World w in worlds.Values) { if (w.Image != null) w.Image.Dispose(); w.Image = null; }
        }

        void Paint(World w, Color air)
        {
            if (w.Image == null)
            {
                w.Pixels = new int[side * side];
                w.Image = new Bitmap(side, side, PixelFormat.Format32bppArgb);
            }
            int turn = (int)w.Spin, open = 256 - (int)(w.Damage * 245), heat = (int)(w.Damage * 90);
            for (int i = 0; i < w.Pixels.Length; i++)
            {
                if (cover[i] == 0) continue;
                int spot = atV[i] * MapW + (atU[i] + turn & MapW - 1), c = w.Map[spot];
                int l = Math.Max(light[i], c >> 24 & 255), e = rim[i];
                int r = ((c >> 16 & 255) * l >> 8) + (air.R * e >> 8), g = ((c >> 8 & 255) * l >> 8) + (air.G * e >> 8),
                    b = ((c & 255) * l >> 8) + (air.B * e >> 8);
                int crack = w.Faults[spot] - open;
                if (crack > 0) // glowing cracks: white-hot in the middle, orange at the sides
                {
                    int k = Math.Min(256, crack * 6);
                    r += (255 - r) * k >> 8; g += (150 + crack / 3 - g) * k >> 8; b += (40 + crack / 3 - b) * k >> 8;
                }
                r += heat;
                w.Pixels[i] = cover[i] << 24 | Math.Min(255, r) << 16 | Math.Min(255, Math.Max(0, g)) << 8 | Math.Min(255, Math.Max(0, b));
            }
            BitmapData data = w.Image.LockBits(new Rectangle(0, 0, side, side), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(w.Pixels, 0, data.Scan0, w.Pixels.Length);
            w.Image.UnlockBits(data);
        }

        // Draws one world around (0, 0).
        public void DrawWorld(Graphics g, Quick quick, float scale, float clock)
        {
            World w = WorldOf(quick);
            Color a = Look.Colors[quick.Color][0], b = Look.Colors[quick.Color][1];
            const float R = WorldRadius;
            ShapeSphere((int)Math.Ceiling(R * 2 * scale * 1.1f));
            Paint(w, a);

            GraphicsState state = g.Save();
            if (w.Shake > 0)
                g.TranslateTransform(4 * w.Shake * (float)Math.Sin(clock * 71), 4 * w.Shake * (float)Math.Cos(clock * 57));
            Look.Spot(g, PointF.Empty, R * 1.75f, Look.Mix(Color.FromArgb(105 + (int)(80 * w.Shield), a), Color.FromArgb(200, 255, 110, 50), w.Damage * 0.8f));
            bool ringed = quick.Color == 3 || quick.Color == 7;
            if (ringed) DrawRing(g, a, 180);
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(w.Image, -R - 0.5f, -R - 0.5f, R * 2 + 1, R * 2 + 1);
            if (ringed) DrawRing(g, a, 0);
            g.Restore(state);

            if (w.Shield > 0.03f)
            {
                float s = R + 7;
                using (Brush bubble = new SolidBrush(Color.FromArgb((int)(34 * w.Shield), 170, 230, 255)))
                    g.FillEllipse(bubble, -s, -s, s * 2, s * 2);
                using (LinearGradientBrush sweep = new LinearGradientBrush(new RectangleF(-s - 3, -s - 3, s * 2 + 6, s * 2 + 6),
                    Color.FromArgb((int)(255 * w.Shield), 210, 245, 255), Color.FromArgb((int)(70 * w.Shield), b), clock * 220 % 360))
                using (Pen edge = new Pen(sweep, 2.2f)) g.DrawEllipse(edge, -s, -s, s * 2, s * 2);
            }
        }

        static void DrawRing(Graphics g, Color color, float from)
        {
            GraphicsState state = g.Save();
            g.RotateTransform(-18);
            using (Pen wide = new Pen(Color.FromArgb(150, color), 3.4f))
            using (Pen thin = new Pen(Color.FromArgb(210, 255, 255, 255), 0.9f))
            {
                g.DrawArc(wide, -40, -10, 80, 20, from, 180);
                g.DrawArc(thin, -36, -8.4f, 72, 16.8f, from, 180);
            }
            g.Restore(state);
        }

        public void DrawSparks(Graphics g)
        {
            foreach (Spark s in sparks)
            {
                int alpha = (int)(255 * Math.Min(1, s.Life * 1.6f));
                if (s.Rock > 0) // a tumbling chunk of a world
                {
                    float turn = s.Life * 5 + s.Rock;
                    PointF[] chunk = new PointF[5];
                    for (int i = 0; i < 5; i++)
                    {
                        double a = turn + i * Math.PI * 0.4;
                        float r = s.Rock * (i % 2 == 0 ? 1 : 0.68f);
                        chunk[i] = new PointF(s.X + (float)Math.Cos(a) * r, s.Y + (float)Math.Sin(a) * r);
                    }
                    using (Brush stone = new SolidBrush(Color.FromArgb(alpha, s.Color))) g.FillPolygon(stone, chunk);
                    continue;
                }
                using (Pen pen = new Pen(Color.FromArgb(alpha, s.Color), 1.8f))
                    g.DrawLine(pen, s.X, s.Y, s.X - s.Vx * 0.05f, s.Y - s.Vy * 0.05f);
            }
        }

        // ------------------------------------------------------- where lightning starts

        // The user's picture against the screen edge, if there is one, and two orbs of energy that
        // take turns striking the worlds. "at" is on the edge and "size" is the picture's height.
        // "side" is 1 at the right edge and -1 at the left.
        public void DrawSource(Graphics g, PointF at, float size, float side, float clock, Func<Quick, PointF> where, bool aura)
        {
            float charge = ChargeLevel, wide = size * PictureShape;
            if (aura) Look.Spot(g, at, size * 0.66f, Color.FromArgb((int)(70 + 70 * charge + 60 * anger), 40, 220, 110));
            if (Picture != null)
            {
                GraphicsState state = g.Save();
                // the extra 3 hides the seam at the edge while it shakes
                g.TranslateTransform(at.X + side * (3 + anger * 3 * (float)Math.Sin(clock * 60)), at.Y + 3 * (float)Math.Sin(clock * 1.3f));
                g.ScaleTransform(side, 1);
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(Picture, -wide, -size / 2, wide, size);
                g.Restore(state);
            }

            int casting = target == null ? -1 : where(target).Y < at.Y ? 0 : 1;
            float reach = Picture == null ? 0.42f : 0.96f; // closer to the arrow when there is no picture
            for (int i = 0; i < 2; i++)
            {
                float level = i == casting ? charge : 0;
                PointF orb = new PointF(at.X - side * wide * reach, at.Y + (i == 0 ? -0.24f : 0.27f) * size + 5 * (float)Math.Sin(clock * 2 + i * 2));
                Look.Spot(g, orb, 13 + 22 * level, Color.FromArgb((int)(120 + 120 * level), 60, 255, 120));
                float core = 2.5f + 4 * level;
                using (Brush white = new SolidBrush(Color.FromArgb((int)(150 + 105 * level), 232, 255, 226)))
                    g.FillEllipse(white, orb.X - core, orb.Y - core, core * 2, core * 2);
                if (i == casting && Firing) DrawBolt(g, orb, where(target), clock);
            }
        }

        void DrawBolt(Graphics g, PointF from, PointF to, float clock)
        {
            float fade = 1 - (phase - Charge) / Fire;
            if (fade <= 0) return;
            float dx = to.X - from.X, dy = to.Y - from.Y, far = Math.Max(1, (float)Math.Sqrt(dx * dx + dy * dy));
            float stop = (far - WorldRadius * 0.8f) / far;
            Random jag = new Random((int)(clock * 24)); // a new shape 24 times a second
            for (int strand = 0; strand < 2; strand++)
            {
                PointF[] path = new PointF[10];
                for (int i = 0; i < path.Length; i++)
                {
                    float t = i / (path.Length - 1f) * stop, bend = i == 0 || i == path.Length - 1 ? 0 : ((float)jag.NextDouble() - 0.5f) * (26 + 16 * strand);
                    path[i] = new PointF(from.X + dx * t - dy / far * bend, from.Y + dy * t + dx / far * bend);
                }
                float[] widths = { 11, 5.5f, 2 };
                Color[] colors = { Color.FromArgb(80, 20, 220, 90), Color.FromArgb(170, 70, 255, 120), Color.FromArgb(255, 236, 255, 226) };
                for (int i = strand; i < 3; i++)
                    using (Pen pen = new Pen(Color.FromArgb((int)(colors[i].A * fade), colors[i]), widths[i] / (1 + strand * 0.6f)))
                    {
                        pen.LineJoin = LineJoin.Round;
                        pen.StartCap = pen.EndCap = LineCap.Round;
                        g.DrawLines(pen, path);
                    }
            }
            Look.Spot(g, new PointF(from.X + dx * stop, from.Y + dy * stop), 34, Color.FromArgb((int)(230 * fade), 130, 255, 150));
        }

        // --------------------------------------------------------------- space

        Bitmap space;
        SizeF spaceSize;
        float spaceScale;

        // Stars and nebulas in a half disc, drawn once and reused. The flat side is on the right.
        public Bitmap Space(SizeF size, float scale)
        {
            if (space != null && spaceSize == size && spaceScale == scale) return space;
            if (space != null) space.Dispose();
            spaceSize = size;
            spaceScale = scale;
            space = new Bitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(space))
            using (GraphicsPath disc = new GraphicsPath())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(scale, scale);
                float rx = size.Width - 4, ry = size.Height / 2 + 24, w = size.Width, h = size.Height;
                disc.AddEllipse(w - rx, h / 2 - ry, rx * 2, ry * 2);
                using (Brush dark = new SolidBrush(Color.FromArgb(226, 9, 8, 24))) g.FillPath(dark, disc);
                g.SetClip(disc);
                Look.Spot(g, new PointF(w * 0.55f, h * 0.24f), h * 0.3f, Color.FromArgb(70, 60, 110, 255));
                Look.Spot(g, new PointF(w * 0.5f, h * 0.75f), h * 0.32f, Color.FromArgb(74, 230, 60, 130));
                Look.Spot(g, new PointF(w, h * 0.5f), h * 0.34f, Color.FromArgb(110, 110, 40, 200));
                Random r = new Random(7);
                for (int i = 0; i < 210; i++)
                {
                    float dot = 0.5f + (float)Math.Pow(r.NextDouble(), 5) * 1.9f;
                    using (Brush star = new SolidBrush(Color.FromArgb(90 + r.Next(165), 220 + r.Next(35), 225 + r.Next(30), 255)))
                        g.FillEllipse(star, (float)r.NextDouble() * w, (float)r.NextDouble() * h, dot * 1.4f, dot * 1.4f);
                }
                g.ResetClip();
                using (Pen rim = new Pen(Color.FromArgb(120, 160, 130, 255), 1.6f)) g.DrawPath(rim, disc);
            }
            return space;
        }

        // A few brighter stars that twinkle on top of the still ones.
        public static void Twinkle(Graphics g, SizeF size, bool leftEdge, float clock)
        {
            for (int i = 0; i < 14; i++)
            {
                double a = -1.35 + 2.7 * (i * 0.618 % 1), far = 0.35 + 0.55 * (i * 0.367 % 1);
                float x = (float)(size.Width * far * Math.Cos(a)), y = size.Height / 2 + (float)(size.Height / 2 * far * Math.Sin(a));
                if (!leftEdge) x = size.Width - x;
                float s = 1.2f + 2.6f * (float)Math.Max(0, Math.Sin(clock * (1.1 + i % 5 * 0.35) + i * 2));
                using (Pen ray = new Pen(Color.FromArgb(200, 235, 240, 255), 0.9f))
                {
                    g.DrawLine(ray, x - s, y, x + s, y);
                    g.DrawLine(ray, x, y - s, x, y + s);
                }
            }
        }
    }

    // Colors, icons and small drawing helpers.
    static class Look
    {
        public static readonly Color Plain = Color.FromArgb(203, 213, 235);
        public static readonly Color[][] Colors =
        {
            new Color[] { Color.FromArgb(72, 190, 255), Color.FromArgb(120, 124, 255) },
            new Color[] { Color.FromArgb(66, 226, 164), Color.FromArgb(44, 178, 232) },
            new Color[] { Color.FromArgb(255, 190, 84), Color.FromArgb(255, 112, 84) },
            new Color[] { Color.FromArgb(196, 140, 255), Color.FromArgb(246, 106, 190) },
            new Color[] { Color.FromArgb(255, 122, 142), Color.FromArgb(255, 170, 98) },
            new Color[] { Color.FromArgb(196, 236, 92), Color.FromArgb(56, 204, 142) },
            new Color[] { Color.FromArgb(178, 228, 255), Color.FromArgb(112, 156, 255) },
            new Color[] { Color.FromArgb(214, 222, 238), Color.FromArgb(255, 196, 104) }
        };

        static readonly Dictionary<string, Image> icons = new Dictionary<string, Image>();
        static readonly Dictionary<string, bool> folders = new Dictionary<string, bool>();

        // The icon Windows shows for an app or file; null for folders or if there is none.
        public static Image IconFor(string path)
        {
            Image image;
            if (icons.TryGetValue(path, out image)) return image;
            try
            {
                if (File.Exists(path))
                    using (Icon icon = Icon.ExtractAssociatedIcon(path))
                        if (icon != null) image = icon.ToBitmap();
            }
            catch (Exception) { image = null; } // the button shows initials instead
            icons[path] = image;
            return image;
        }

        // Remembered, so the disk isn't checked on every frame.
        public static bool IsFolder(string path)
        {
            bool folder;
            if (!folders.TryGetValue(path, out folder)) folders[path] = folder = Directory.Exists(path);
            return folder;
        }

        // Look again after a button was added or changed.
        public static void ForgetIcons()
        {
            foreach (Image image in icons.Values) if (image != null) image.Dispose();
            icons.Clear();
            folders.Clear();
        }

        // My Site -> MS, ChatGPT -> CG, Claude -> Cl
        public static string Initials(string name)
        {
            string[] words = name.Split(new char[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return "?";
            string first = words[0].Substring(0, 1).ToUpperInvariant();
            if (words.Length > 1) return first + words[1].Substring(0, 1).ToUpperInvariant();
            for (int i = 1; i < words[0].Length; i++)
                if (char.IsUpper(words[0][i]) && char.IsLower(words[0][i - 1])) return first + words[0][i];
            return first + (words[0].Length > 1 ? words[0].Substring(1, 1) : "");
        }

        public static void DrawFolder(Graphics g, float cy, Color a, Color b)
        {
            using (GraphicsPath back = Rounded(new RectangleF(-16, cy - 13, 15, 11), 2.5f))
            using (GraphicsPath front = Rounded(new RectangleF(-16, cy - 9, 32, 21), 3.5f))
            using (Brush dark = new SolidBrush(Mix(b, Color.Black, 0.25f)))
            using (Brush light = new LinearGradientBrush(new RectangleF(-17, cy - 10, 34, 23), Mix(a, Color.White, 0.2f), b, 50f))
            {
                g.FillPath(dark, back);
                g.FillPath(light, front);
            }
        }

        public static void Text(Graphics g, string text, string family, float size, Brush ink, float x, float y, float width)
        {
            using (FontFamily face = Family(family))
            using (Font font = new Font(face, size, FontStyle.Regular, GraphicsUnit.Pixel))
            using (StringFormat format = new StringFormat(StringFormatFlags.NoWrap))
            {
                format.Alignment = StringAlignment.Center;
                format.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(text, font, ink, new RectangleF(x, y, width, size * 1.6f), format);
            }
        }

        static FontFamily Family(string name)
        {
            try { return new FontFamily(name); }
            catch (ArgumentException) { return new FontFamily(GenericFontFamilies.SansSerif); }
        }

        // A soft round light.
        public static void Spot(Graphics g, PointF at, float radius, Color color)
        {
            using (GraphicsPath circle = new GraphicsPath())
            {
                circle.AddEllipse(at.X - radius, at.Y - radius, radius * 2, radius * 2);
                using (PathGradientBrush light = new PathGradientBrush(circle))
                {
                    light.CenterPoint = at;
                    light.CenterColor = color;
                    light.SurroundColors = new Color[] { Color.FromArgb(0, color) };
                    g.FillPath(light, circle);
                }
            }
        }

        // White text with a dark outline, for use on top of pictures.
        public static void Outlined(Graphics g, string text, string family, float size, float x, float y, float width)
        {
            using (FontFamily face = Family(family))
            using (GraphicsPath path = new GraphicsPath())
            using (StringFormat format = new StringFormat(StringFormatFlags.NoWrap))
            using (Pen edge = new Pen(Color.FromArgb(175, 8, 8, 22), 3f))
            {
                format.Alignment = StringAlignment.Center;
                format.Trimming = StringTrimming.EllipsisCharacter;
                path.AddString(text, face, (int)FontStyle.Regular, size, new RectangleF(x, y, width, size * 1.6f), format);
                edge.LineJoin = LineJoin.Round;
                g.DrawPath(edge, path);
                g.FillPath(Brushes.White, path);
            }
        }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // -------------------------------------------------------------------- widget

    sealed class DeckForm : Form
    {
        // Space above the keys in their usual place.
        public const int FromTop = 32;
        readonly Settings settings;
        readonly Deck deck;
        readonly float scale;
        Point grabbed, start; // pointer and window position when a key was pressed
        readonly ContextMenuStrip menu;
        bool dragging;
        Rectangle shown;    // where the window really is
        RectangleF part;    // and which part of the deck it shows

        public event Action<int> KeyClicked;
        public event Action Woken, Moved;

        public DeckForm(Settings settings, Deck deck, ContextMenuStrip menu)
        {
            this.settings = settings;
            this.deck = deck;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            Text = "Quick Deck";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = !Native.IsWindows;
            Bounds = shown = Place();
            part = deck.View;
            this.menu = menu;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                if (Native.IsWindows)
                {
                    cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW;
                    // Owned by the desktop, so "Show desktop" (Win+D) leaves it visible.
                    // (Windows Forms also asks for this before the constructor has run, when settings is null.)
                    if (settings != null && !settings.Floating) cp.Parent = Native.FindWindow("Progman", null);
                }
                return cp;
            }
        }

        Rectangle Place()
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            if (settings.Placed) area = Screen.GetWorkingArea(new Rectangle(settings.At, new Size(1, 1)));
            deck.Room = new SizeF(area.Width / scale, area.Height / scale);
            RectangleF view = deck.View;
            Size size = new Size((int)Math.Ceiling(view.Width * scale), (int)Math.Ceiling(view.Height * scale));
            if (settings.Layout == Arrange.Arc) // against the edge, centered
                return new Rectangle(settings.LeftEdge ? area.Left : area.Right - size.Width,
                    area.Top + (int)Math.Round(view.Y * scale), size.Width, size.Height);
            Point at = settings.Placed ? settings.At : new Point(area.Right - size.Width - (int)(8 * scale),
                area.Top + (int)((FromTop - Deck.Pad) * scale));
            // Always fully on a screen, even after a monitor is unplugged.
            at.X = Math.Max(area.Left, Math.Min(at.X, area.Right - size.Width));
            at.Y = Math.Max(area.Top, Math.Min(at.Y, area.Bottom - size.Height));
            return new Rectangle(at, size);
        }

        public void Render()
        {
            shown = Place();
            part = deck.View;
            if (Native.IsWindows) // moves, resizes and paints in one go, so nothing flickers
                using (Bitmap bmp = deck.Draw(scale)) Native.SetLayered(Handle, bmp, shown.Location);
            if (Bounds != shown)
            {
                // Windows Forms isn't told about a size set by SetLayered, so tell it.
                if (Native.IsWindows) UpdateBounds(shown.X, shown.Y, shown.Width, shown.Height);
                else Bounds = shown;
            }
            if (!Native.IsWindows) Invalidate();
        }

        // The pointer can leave the arc without Windows telling us, so look where it is.
        public void WatchPointer()
        {
            deck.PointerInside = deck.Covers(Units(new Point(Cursor.Position.X - shown.X, Cursor.Position.Y - shown.Y)));
        }

        // Behind every window normally; above them when "Keep on top" is ticked.
        public void Restack()
        {
            if (!Native.IsWindows) return;
            if (settings.Floating)
            {
                Native.Place(Handle, Native.HWND_TOPMOST);
                Native.Place(Handle, Native.HWND_TOP); // and in front of other windows that are always on top
                return;
            }
            Native.Place(Handle, Native.HWND_NOTOPMOST);
            Native.Place(Handle, Native.HWND_BOTTOM);
        }

        // From window pixels to deck units.
        PointF Units(Point p)
        {
            return new PointF(p.X / scale + part.X, p.Y / scale + part.Y);
        }

        public int KeyAtScreen(Point screen) { return deck.KeyFrom(Units(PointToClient(screen))); }

        void Track(Point? at)
        {
            deck.Mouse = at.HasValue ? Units(at.Value) : (PointF?)null;
            deck.Hover = at.HasValue ? deck.KeyFrom(deck.Mouse.Value) : -1;
            deck.OnArrow = at.HasValue && deck.ArrowAt(deck.Mouse.Value);
            Cursor want = deck.Hover >= 0 || deck.OnArrow ? Cursors.Hand : Cursors.Default;
            if (Cursor != want) Cursor = want;
            if (Woken != null) Woken();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (settings.Layout != Arrange.Arc && e.Button == MouseButtons.Left && (deck.Down >= 0 || dragging))
            {
                int dx = Cursor.Position.X - grabbed.X, dy = Cursor.Position.Y - grabbed.Y;
                if (!dragging && Math.Abs(dx) + Math.Abs(dy) > 8 * scale) { dragging = true; deck.Down = -1; }
                if (dragging)
                {
                    settings.Placed = true;
                    settings.At = new Point(start.X + dx, start.Y + dy);
                    if (Woken != null) Woken();
                    return;
                }
            }
            Track(e.Location);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!dragging) { deck.Down = -1; Track(null); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Track(e.Location);
            deck.Down = e.Button == MouseButtons.Left ? deck.Hover : -1;
            grabbed = Cursor.Position;
            start = shown.Location;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            Track(e.Location);
            int key = deck.Hover;
            bool clicked = !dragging && e.Button == MouseButtons.Left && key >= 0 && key == deck.Down;
            bool moved = dragging, left = e.Button == MouseButtons.Left;
            deck.Down = -1;
            dragging = false;
            base.OnMouseUp(e);
            if (moved) { settings.At = Place().Location; if (Moved != null) Moved(); }
            if (clicked && KeyClicked != null) KeyClicked(key);
            else if (e.Button == MouseButtons.Right)
            {
                // Opened here rather than through ContextMenuStrip, which ignores clicks outside the size it remembers.
                Activate(); // so that a click elsewhere closes the menu
                menu.Show(Cursor.Position);
            }
            else if (left && deck.OnArrow) deck.ClickArrow();
            else if (left && key < 0) deck.SetOpen(false); // the dark area around the keys
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Restack(); }
        protected override void OnActivated(EventArgs e) { base.OnActivated(e); Restack(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Native.IsWindows) return; // painted through SetLayered
            using (Bitmap bmp = deck.Draw(scale)) e.Graphics.DrawImageUnscaled(bmp, 0, 0);
        }
    }

    sealed class DeckApp : ApplicationContext
    {
        const int FrameMs = 15;
        readonly Settings settings = Settings.Load();
        readonly Deck deck;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Stopwatch watch = Stopwatch.StartNew();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        DeckForm widget;
        ButtonForm editor;
        int menuKey = -1, failures;
        double last, lastCheck = -10, lastOpen = -10;
        Quick lastOpened;
        bool warned, idle, rebuild, wasOpen;

        public DeckApp()
        {
            deck = new Deck(settings);
            BuildMenu();
            timer.Tick += delegate { Tick(); };
            Tick();
            timer.Start();
        }

        // Runs at full frame rate only while something moves; otherwise it sleeps.
        void Tick()
        {
            double now = watch.Elapsed.TotalSeconds;
            float dt = (float)(now - last);
            last = now;
            if (rebuild && widget != null) { widget.Dispose(); widget = null; }
            if (now - lastCheck > 2 || rebuild)
            {
                rebuild = false;
                lastCheck = now;
                deck.Animate = Native.AnimationsOn();
                CheckWidget();
            }
            deck.Hold = menu.Visible;
            if (deck.Open && widget != null) widget.WatchPointer();
            bool moving = false;
            // Small steps keep the springs steady; after a long sleep nothing was moving, so skip ahead.
            if (idle) { deck.Step(Math.Min(dt, Math.Max(0.001f, deck.UntilShine))); moving = deck.Step(0.001f); }
            else
            {
                dt = Math.Min(dt, 0.1f);
                for (; dt > 0; dt -= 0.008f) moving = deck.Step(Math.Min(dt, 0.008f));
            }
            if (deck.Open && !wasOpen && widget != null && !menu.Visible) widget.Restack(); // the planets go in front as they come out
            wasOpen = deck.Open;
            Render();
            idle = !moving && !deck.Open;
            timer.Interval = moving ? FrameMs : deck.Open ? 40 : deck.Animate ? Math.Max(FrameMs, Math.Min(2000, (int)(deck.UntilShine * 1000))) : 2000;
        }

        void Wake()
        {
            if (!idle) return;
            idle = false;
            last = watch.Elapsed.TotalSeconds;
            timer.Interval = FrameMs;
        }

        // Windows closes the widget if Explorer restarts; bring it back once the desktop is there.
        void CheckWidget()
        {
            if (widget != null && (widget.IsDisposed || !widget.IsHandleCreated)) { widget.Dispose(); widget = null; }
            // The arrow stays out of the way of full-screen videos, games and presentations.
            if (widget != null)
            {
                bool show = settings.Layout != Arrange.Arc || !Native.FullScreenApp();
                if (widget.Visible != show) widget.Visible = show;
            }
            if (widget != null || (Native.IsWindows && Native.FindWindow("Progman", null) == IntPtr.Zero)) return;
            try
            {
                widget = new DeckForm(settings, deck, menu);
                widget.KeyClicked += KeyClicked;
                widget.Woken += Wake;
                widget.Moved += Save;
                widget.Show();
            }
            catch (Exception e)
            {
                widget = null;
                failures += 99; // nothing is on screen at all, so say so within seconds
                DisplayFailed(e);
            }
        }

        void Render()
        {
            if (widget == null || widget.IsDisposed || !widget.Visible) return;
            try { widget.Render(); failures = 0; }
            catch (Exception e) { DisplayFailed(e); }
        }

        // A failed frame can be harmless, so rebuild now and then and speak up only once.
        void DisplayFailed(Exception e)
        {
            failures++;
            if (failures % 60 == 0 && widget != null) { widget.Dispose(); widget = null; }
            if (failures < 300 || warned) return;
            warned = true;
            MessageBox.Show("The deck can't be drawn on the desktop right now. Quick Deck will keep trying.\n\n"
                + e.Message, "Quick Deck");
        }

        void KeyClicked(int index)
        {
            deck.Click(index);
            Wake();
            if (index >= settings.Buttons.Count) { EditButton(-1); return; }
            Quick quick = settings.Buttons[index];
            double now = watch.Elapsed.TotalSeconds;
            if (quick == lastOpened && now - lastOpen < 0.7) return; // a double-click opens it once
            lastOpened = quick;
            lastOpen = now;
            // On its own thread, so the animation stays smooth while Windows opens it.
            DeckForm target = widget;
            Thread opener = new Thread(delegate()
            {
                string problem = quick.Open();
                if (problem == null) return;
                try { target.BeginInvoke(new Action(delegate { MessageBox.Show(problem, "Quick Deck"); })); }
                catch (InvalidOperationException) { } // the widget closed meanwhile
            });
            opener.SetApartmentState(ApartmentState.STA);
            opener.IsBackground = true;
            opener.Start();
        }

        void Save()
        {
            string error = settings.Save();
            if (error != null)
                MessageBox.Show("This change will last until you exit Quick Deck, but it could not be saved.\n\n"
                    + error, "Quick Deck");
        }

        // index -1 adds a new button.
        void EditButton(int index)
        {
            if (editor != null && !editor.IsDisposed) { editor.Activate(); return; }
            Quick old = index < 0 ? null : settings.Buttons[index];
            editor = new ButtonForm(old, delegate(Quick made)
            {
                List<Quick> next = new List<Quick>(settings.Buttons);
                int at = old == null ? -1 : next.IndexOf(old); // it may have moved since
                made.Color = at >= 0 ? old.Color : settings.FreshColor();
                if (at >= 0) next[at] = made;
                else if (next.Count < Settings.MaxButtons) next.Add(made);
                else return "There is no room for another button. Remove one first.";
                string error = ChangeButtons(next);
                if (error == null && at >= 0) { deck.Replace(old, made); deck.Forget(old); }
                return error;
            });
            editor.Show();
            editor.Activate();
        }

        // Returns null once saved; on failure the buttons stay as they were.
        string ChangeButtons(List<Quick> next)
        {
            List<Quick> before = settings.Buttons;
            settings.Buttons = next;
            string error = settings.Save();
            if (error != null) { settings.Buttons = before; return "The buttons could not be saved.\n\n" + error; }
            Look.ForgetIcons();
            Wake();
            return null;
        }

        void MoveButton(int from, int to)
        {
            List<Quick> next = new List<Quick>(settings.Buttons);
            Quick moving = next[from];
            next.RemoveAt(from);
            if (to >= 0) next.Insert(to, moving); // -1 removes it
            string error = ChangeButtons(next);
            if (error != null) MessageBox.Show(error, "Quick Deck");
            else if (to < 0) deck.Forget(moving);
        }

        void SetTiming()
        {
            using (TimingForm window = new TimingForm(settings))
            {
                if (window.ShowDialog() != DialogResult.OK) return;
                settings.Collide = window.Collide;
                settings.DriftAfter = window.DriftAfter;
                settings.DriftTime = window.DriftTime;
            }
            Save();
            deck.RestartDrift();
            Wake();
        }

        void ToggleSky()
        {
            settings.Space = !settings.Space;
            Save();
            deck.Show(2.2f); // so the difference can be seen
            Wake();
        }

        void SetLayout(Arrange layout, bool leftEdge)
        {
            settings.Layout = layout;
            settings.LeftEdge = leftEdge;
            settings.Placed = false; // the shape changed, so start from its usual spot
            Save();
            deck.Restart();
            if (layout == Arrange.Arc) deck.Show(2.2f);
            rebuild = true;
            Wake();
        }

        void BuildMenu()
        {
            ToolStripMenuItem layout = new ToolStripMenuItem("Layout");
            ToolStripMenuItem row = new ToolStripMenuItem("Horizontal");
            ToolStripMenuItem column = new ToolStripMenuItem("Vertical (top to bottom)");
            ToolStripMenuItem arcRight = new ToolStripMenuItem("Arrow on right edge (semicircle)");
            ToolStripMenuItem arcLeft = new ToolStripMenuItem("Arrow on left edge (semicircle)");
            row.Click += delegate { SetLayout(Arrange.Row, false); };
            column.Click += delegate { SetLayout(Arrange.Column, false); };
            arcRight.Click += delegate { SetLayout(Arrange.Arc, false); };
            arcLeft.Click += delegate { SetLayout(Arrange.Arc, true); };
            ToolStripMenuItem theme = new ToolStripMenuItem("Multiverse theme for the semicircle");
            theme.Click += delegate { settings.Multiverse = !settings.Multiverse; Save(); Wake(); };
            ToolStripMenuItem sky = new ToolStripMenuItem("Show space behind the worlds");
            sky.Click += delegate { ToggleSky(); };
            ToolStripMenuItem timing = new ToolStripMenuItem("Collision timing...");
            timing.Click += delegate { SetTiming(); };
            layout.DropDownItems.AddRange(new ToolStripItem[] { row, column, arcRight, arcLeft, new ToolStripSeparator(), theme, sky, timing });

            ToolStripMenuItem edit = new ToolStripMenuItem("Edit button...");
            ToolStripMenuItem left = new ToolStripMenuItem("Move back");
            ToolStripMenuItem right = new ToolStripMenuItem("Move forward");
            ToolStripMenuItem remove = new ToolStripMenuItem("Remove button");
            ToolStripSeparator line = new ToolStripSeparator();
            ToolStripMenuItem add = new ToolStripMenuItem("Add button...");
            ToolStripMenuItem home = new ToolStripMenuItem("Put back in the corner");
            ToolStripMenuItem top = new ToolStripMenuItem("Keep on top of other windows");
            ToolStripMenuItem start = new ToolStripMenuItem("Start with Windows");
            ToolStripMenuItem exit = new ToolStripMenuItem("Exit");

            edit.Click += delegate { EditButton(menuKey); };
            left.Click += delegate { MoveButton(menuKey, menuKey - 1); };
            right.Click += delegate { MoveButton(menuKey, menuKey + 1); };
            remove.Click += delegate { MoveButton(menuKey, -1); };
            add.Click += delegate { EditButton(-1); };
            home.Click += delegate { settings.Placed = false; Save(); Wake(); };
            top.Click += delegate
            {
                settings.OnTop = !settings.OnTop;
                Save();
                rebuild = true;
                Wake();
            };
            start.Click += delegate
            {
                try { Startup.Enabled = !Startup.Enabled; }
                catch (Exception e) { MessageBox.Show("Windows did not allow that change.\n\n" + e.Message, "Quick Deck"); }
            };
            exit.Click += delegate { timer.Stop(); if (widget != null) widget.Dispose(); ExitThread(); };

            menu.Opening += delegate
            {
                // Right-clicking a button adds that button's own choices at the top.
                menuKey = widget == null ? -1 : widget.KeyAtScreen(Cursor.Position);
                if (menuKey >= settings.Buttons.Count) menuKey = -1;
                bool onKey = menuKey >= 0;
                edit.Visible = left.Visible = right.Visible = remove.Visible = line.Visible = onKey;
                if (onKey)
                {
                    string name = settings.Buttons[menuKey].Name.Replace("&", "&&");
                    edit.Text = "Edit " + name + "...";
                    remove.Text = "Remove " + name;
                    left.Enabled = menuKey > 0;
                    right.Enabled = menuKey < settings.Buttons.Count - 1;
                }
                add.Enabled = settings.Buttons.Count < Settings.MaxButtons;
                bool arc = settings.Layout == Arrange.Arc;
                row.Checked = settings.Layout == Arrange.Row;
                column.Checked = settings.Layout == Arrange.Column;
                arcRight.Checked = arc && !settings.LeftEdge;
                arcLeft.Checked = arc && settings.LeftEdge;
                theme.Checked = settings.Multiverse;
                theme.Enabled = arc;
                sky.Enabled = timing.Enabled = arc && settings.Multiverse;
                sky.Checked = settings.Space;
                home.Enabled = settings.Placed;
                top.Checked = settings.Floating;
                top.Enabled = !arc; // the arrow is always on top
                try { start.Checked = Startup.Enabled; start.Enabled = true; }
                catch (Exception) { start.Checked = false; start.Enabled = false; } // registry blocked
            };
            menu.Items.AddRange(new ToolStripItem[]
                { edit, left, right, remove, line, add, layout, home, top, start, new ToolStripSeparator(), exit });
        }
    }

    // -------------------------------------------------------------- button window

    // When the worlds collide.
    sealed class TimingForm : Form
    {
        readonly CheckBox collide = new CheckBox();
        readonly TextBox after = new TextBox(), time = new TextBox();
        readonly float zoom; // screen scaling; everything is placed by hand, so nothing is scaled twice

        public bool Collide { get { return collide.Checked; } }
        public int DriftAfter { get; private set; }
        public int DriftTime { get; private set; }

        public TimingForm(Settings settings)
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) zoom = g.DpiX / 96f;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9f);
            Text = "Collision timing";
            ClientSize = At(0, 0, 430, 226).Size;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            collide.Text = "Earths collide";
            collide.Bounds = At(16, 14, 390, 24);
            collide.Checked = settings.Collide;
            Controls.Add(collide);
            AddRow("Start moving together after", after, 50, settings.DriftAfter, 0, Settings.LongestWait);
            AddRow("Collide after moving for", time, 84, settings.DriftTime, Settings.ShortestDrift, Settings.LongestDrift);
            AddLabel("The count starts each time you open the arrow.", 16, 120, 400);
            AddLabel("It pauses while you point at an Earth.", 16, 140, 400);

            Button ok = new Button { Text = "Save", Bounds = At(238, 182, 84, 28) };
            Button cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Bounds = At(330, 182, 84, 28) };
            ok.Click += delegate { SaveAndClose(); };
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            collide.CheckedChanged += delegate { after.Enabled = time.Enabled = collide.Checked; };
            after.Enabled = time.Enabled = collide.Checked;
        }

        Rectangle At(int x, int y, int w, int h)
        {
            return new Rectangle((int)(x * zoom), (int)(y * zoom), (int)(w * zoom), (int)(h * zoom));
        }

        void AddLabel(string text, int x, int y, int w)
        {
            Controls.Add(new Label { Text = text, AutoSize = false, Bounds = At(x, y, w, 20) });
        }

        void AddRow(string text, TextBox box, int y, int value, int least, int most)
        {
            AddLabel(text, 16, y + 3, 190);
            box.Bounds = At(210, y, 60, 24);
            box.MaxLength = 3;
            box.TextAlign = HorizontalAlignment.Right;
            box.Text = value.ToString(CultureInfo.InvariantCulture);
            box.AccessibleName = text + ", in seconds";
            box.KeyPress += delegate(object sender, KeyPressEventArgs e)
            {
                if (!char.IsControl(e.KeyChar) && (e.KeyChar < '0' || e.KeyChar > '9')) e.Handled = true; // digits only
            };
            Controls.Add(box);
            AddLabel("seconds (" + least + " to " + most + ")", 276, y + 3, 145);
        }

        void SaveAndClose()
        {
            int wait, drift;
            if (!Read(after, 0, Settings.LongestWait, out wait) || !Read(time, Settings.ShortestDrift, Settings.LongestDrift, out drift)) return;
            DriftAfter = wait;
            DriftTime = drift;
            DialogResult = DialogResult.OK;
        }

        bool Read(TextBox box, int least, int most, out int seconds)
        {
            if (int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out seconds)
                && seconds >= least && seconds <= most) return true;
            MessageBox.Show(this, "Type a number of seconds from " + least + " to " + most + ".", "Quick Deck");
            box.Focus();
            box.SelectAll();
            return false;
        }
    }

    // Adds or edits one quick button.
    sealed class ButtonForm : Form
    {
        readonly Func<Quick, string> save; // returns null, or why it failed
        readonly TextBox target = new TextBox(), name = new TextBox();
        string suggested = "";

        public ButtonForm(Quick quick, Func<Quick, string> save)
        {
            this.save = save;
            SuspendLayout();
            Font = new Font("Segoe UI", 9f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = quick == null ? "Add quick button" : "Edit quick button";
            ClientSize = new Size(440, 196);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            Controls.Add(new Label { Text = "Type a website address, or choose a folder or app.",
                Bounds = new Rectangle(14, 14, 410, 20) });
            Controls.Add(new Label { Text = "Opens", Bounds = new Rectangle(14, 45, 60, 20) });
            target.Bounds = new Rectangle(80, 42, 344, 24);
            target.MaxLength = Quick.MaxTarget;
            target.AccessibleName = "Opens";
            Button folder = new Button { Text = "Choose folder...", Bounds = new Rectangle(80, 72, 130, 28) };
            Button app = new Button { Text = "Choose app or file...", Bounds = new Rectangle(218, 72, 150, 28) };
            Controls.Add(new Label { Text = "Name", Bounds = new Rectangle(14, 115, 60, 20) });
            name.Bounds = new Rectangle(80, 112, 344, 24);
            name.MaxLength = Settings.MaxName;
            name.AccessibleName = "Name";
            Button ok = new Button { Text = "Save", Bounds = new Rectangle(248, 154, 84, 28) };
            Button cancel = new Button { Text = "Cancel", Bounds = new Rectangle(340, 154, 84, 28) };

            if (quick != null) { target.Text = quick.Target; name.Text = quick.Name; }
            target.TextChanged += delegate { Suggest(); };
            folder.Click += delegate { ChooseFolder(); };
            app.Click += delegate { ChooseFile(); };
            ok.Click += delegate { SaveAndClose(); };
            cancel.Click += delegate { Close(); };
            Controls.AddRange(new Control[] { target, folder, app, name, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
            ResumeLayout(false);
        }

        // Fills in the name until the user types their own.
        void Suggest()
        {
            string full = Quick.Normalize(target.Text);
            if (full == null || (name.Text != "" && name.Text != suggested)) return;
            name.Text = suggested = Quick.SuggestName(full);
        }

        void ChooseFolder()
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Choose the folder this button opens";
                if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.SelectedPath;
            }
        }

        void ChooseFile()
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "Choose the app or file this button opens";
                dialog.Filter = "Apps and shortcuts|*.exe;*.lnk|All files|*.*";
                dialog.DereferenceLinks = false; // keep shortcuts as shortcuts
                if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.FileName;
            }
        }

        void SaveAndClose()
        {
            string full = Quick.Normalize(target.Text);
            string problem = null;
            if (full == null) problem = "Type a website such as linkedin.com, or choose a folder or app.";
            else
            {
                Quick made = new Quick { Target = full, Name = name.Text.Trim() };
                if (made.Name == "") made.Name = Quick.SuggestName(full);
                if (!made.IsWeb && !Directory.Exists(full) && !File.Exists(full))
                    problem = "This folder or file can't be found:\n" + full;
                else problem = save(made);
            }
            if (problem == null) { Close(); return; }
            MessageBox.Show(this, problem, "Quick Deck");
            target.Focus();
        }
    }

    // ------------------------------------------------------------------- Windows

    static class Native
    {
        public static readonly bool IsWindows = Environment.OSVersion.Platform == PlatformID.Win32NT;
        public const int WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80;
        public static readonly IntPtr HWND_TOP = IntPtr.Zero;
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }

        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        static extern bool SystemParametersInfo(uint action, uint param, out bool value, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref POINT pos, ref SIZE size,
            IntPtr src, ref POINT srcPos, int key, ref BLENDFUNCTION blend, int flags);

        // Follows Settings > Accessibility > Visual effects > Animation effects.
        public static bool AnimationsOn()
        {
            bool on;
            return !IsWindows || !SystemParametersInfo(0x1042, 0, out on, 0) || on;
        }

        [DllImport("shell32.dll")]
        static extern int SHQueryUserNotificationState(out int state);

        // A full-screen app, game or presentation is showing.
        public static bool FullScreenApp()
        {
            int state;
            return IsWindows && SHQueryUserNotificationState(out state) == 0 && state >= 2 && state <= 4;
        }

        public static void Place(IntPtr hwnd, IntPtr after)
        {
            // no size, no move, no activate
            SetWindowPos(hwnd, after, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }

        // Shows a bitmap with smooth transparent edges as the whole window. Throws if Windows refuses.
        public static void SetLayered(IntPtr hwnd, Bitmap bmp, Point at)
        {
            IntPtr screen = IntPtr.Zero, memory = IntPtr.Zero, handle = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                screen = GetDC(IntPtr.Zero);
                if (screen == IntPtr.Zero) throw new InvalidOperationException("The screen is not available.");
                memory = CreateCompatibleDC(screen);
                if (memory == IntPtr.Zero) throw new InvalidOperationException("Windows is out of drawing resources.");
                handle = bmp.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(memory, handle);
                if (old == IntPtr.Zero) throw new InvalidOperationException("The picture could not be used.");

                POINT pos = new POINT { X = at.X, Y = at.Y }, origin = new POINT();
                SIZE size = new SIZE { W = bmp.Width, H = bmp.Height };
                BLENDFUNCTION blend = new BLENDFUNCTION { Alpha = 255, Format = 1 };
                if (!UpdateLayeredWindow(hwnd, screen, ref pos, ref size, memory, ref origin, 0, ref blend, 2))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(memory, old);
                if (handle != IntPtr.Zero) DeleteObject(handle);
                if (memory != IntPtr.Zero) DeleteDC(memory);
                if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            }
        }
    }
}
