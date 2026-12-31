using System.Text;

sealed class CoachOutput : IDisposable
{
    const string header = "[UnityCrossThreadLogger] Forge2MTGACoach";
    static readonly string legacyHeader = header.Replace("Forge2MTGACoach", "MTGA2ForgeCoach");
    readonly StreamWriter writer;

    public CoachOutput(string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        writer = CreateOutput(destination);
    }

    public void Append(string record)
    {
        writer.WriteLine(record);
        writer.Flush();
    }

    public void Dispose() => writer.Dispose();

    static StreamWriter CreateOutput(string path)
    {
        if (new FileInfo(path).LinkTarget != null)
            throw new IOException("Choose an output directory where Player.log is not a symbolic link.");
        // Check ownership on the same handle used to truncate the output.
        bool existing = File.Exists(path);
        var stream = new FileStream(path, existing ? FileMode.Open : FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.Read);
        try
        {
            if (existing)
            {
                var prefix = new byte[Math.Min(stream.Length, header.Length + 2)];
                stream.ReadExactly(prefix);
                var marker = Encoding.UTF8.GetString(prefix).Split('\n')[0].TrimEnd('\r');
                if (marker != header && marker != legacyHeader)
                    throw new IOException("Player.log belongs to another application. Choose a dedicated directory.");
            }
            stream.Position = 0;
            stream.SetLength(0);
            var result = new StreamWriter(stream, new UTF8Encoding(false));
            result.WriteLine(header);
            result.Flush();
            return result;
        }
        catch { stream.Dispose(); throw; }
    }

}
