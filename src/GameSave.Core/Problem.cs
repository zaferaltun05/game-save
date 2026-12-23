namespace GameSave.Core;

/// <summary>Something the user can understand and act on. The page translates the key; the values fill the text.</summary>
public class Problem(string key, params (string Name, object Value)[] values) : Exception($"{key} {string.Join(", ", values.Select(v => $"{v.Name}={v.Value}"))}".Trim())
{
    public string Key { get; } = key;
    public IReadOnlyDictionary<string, object> Values { get; } = values.ToDictionary(v => v.Name, v => v.Value);

    /// <summary>Makes something understandable of an error of the system. Null means a mistake in this program.</summary>
    public static Problem? From(Exception e) => e switch
    {
        Problem p => p,
        IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) } => new Problem("diskFull"),
        IOException io when SaveFolder.IsBusy(io) => new BusyProblem(""),
        UnauthorizedAccessException => new Problem("noAccess", ("file", "")),
        IOException => new Problem("diskError"),
        _ => null,
    };
}

/// <summary>A file is being written right now. Trying again a little later helps.</summary>
public sealed class BusyProblem(string file) : Problem("busy", ("file", file))
{
    public string File { get; } = file;
}
