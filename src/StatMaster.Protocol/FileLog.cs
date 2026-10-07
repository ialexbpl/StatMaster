using System.Text;

namespace StatMaster.Protocol;

public static class FileLog
{
    public const int KeepDays = 3;

    public static void Start(string appName)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(dir);
        DeleteOlderThan(dir, appName, KeepDays);

        string path = Path.Combine(dir, $"{appName}-{DateTime.Now:yyyy-MM-dd}.txt");
        var file = new StreamWriter(
            new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true
        };

        var gate = new object();
        Console.SetOut(new TeeTextWriter(Console.Out, file, gate));
        Console.SetError(new TeeTextWriter(Console.Error, file, gate));
        Console.WriteLine($"[Log] {path} (keep {KeepDays} days)");
    }

    private static void DeleteOlderThan(string dir, string appName, int keepDays)
    {
        DateTime cutoff = DateTime.Now.Date.AddDays(-keepDays);
        string prefix = appName + "-";
        foreach (string file in Directory.GetFiles(dir, prefix + "*.txt"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (name.Length <= prefix.Length)
                continue;
            if (DateTime.TryParse(name[prefix.Length..], out DateTime day) && day.Date < cutoff)
                File.Delete(file);
        }
    }

    private sealed class TeeTextWriter : TextWriter
    {
        private readonly TextWriter _console;
        private readonly TextWriter _file;
        private readonly object _gate;

        public TeeTextWriter(TextWriter console, TextWriter file, object gate)
        {
            _console = console;
            _file = file;
            _gate = gate;
        }

        public override Encoding Encoding => _console.Encoding;

        public override void Write(char value)
        {
            _console.Write(value);
            lock (_gate)
                _file.Write(value);
        }

        public override void Write(string? value)
        {
            _console.Write(value);
            if (value is null)
                return;
            lock (_gate)
                _file.Write(value);
        }

        public override void WriteLine(string? value)
        {
            _console.WriteLine(value);
            lock (_gate)
                _file.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {value}");
        }

        public override void Flush()
        {
            _console.Flush();
            lock (_gate)
                _file.Flush();
        }
    }
}
