using System.Text;

namespace GameSave.Tests;

/// <summary>A vault and a save folder of their own for every test, inside the build folder.</summary>
public abstract class Place : IDisposable
{
    protected string Root { get; } = Path.Combine(AppContext.BaseDirectory, "tmp", Guid.NewGuid().ToString("N")[..12]);
    protected string Saves { get; }
    protected Clock Time { get; } = new();
    private Vault? _vault;
    protected Vault Vault => _vault ??= new Vault(Path.Combine(Root, "vault"), Time);

    protected Place()
    {
        Saves = Path.Combine(Root, "Kayıtlı Oyunlar", "Şövalye");
        Directory.CreateDirectory(Saves);
    }

    protected void Reopen()
    {
        _vault?.Dispose();
        _vault = null;
    }

    protected string At(string name) => Path.Combine(Saves, name.Replace('/', Path.DirectorySeparatorChar));
    protected void Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), text);
    }
    protected string Read(string name) => File.ReadAllText(At(name));

    protected Game AddGame(int keepLast = 20, int keepDays = 0, bool watch = false) => Vault.AddGame(new GameInput("Şövalye", "Steam", "1", Saves, watch, 1, keepLast, keepDays));
    protected Snapshot Backup(Game game, string note = "") => Vault.BackupAsync(game.Id, note, patience: TimeSpan.Zero).GetAwaiter().GetResult();
    protected Snapshot? Auto(Game game) => Vault.BackupIfChangedAsync(game.Id).GetAwaiter().GetResult();
    protected RestoreResult Restore(Snapshot s, bool keepExtra = false) => Vault.RestoreAsync(s.Id, keepExtra).GetAwaiter().GetResult();
    protected string BlobOf(Snapshot s, string name) => new BlobStore(Path.Combine(Root, "other")).PathOf(Vault.Files(s.Id).Single(f => f.Path == name).Sha256).Replace(Path.Combine(Root, "other"), Path.Combine(Root, "vault", "blobs"));
    protected int BlobCount => Directory.GetFiles(Path.Combine(Root, "vault", "blobs"), "*.gz", SearchOption.AllDirectories).Length;

    protected static T Refused<T>(string key, Func<T> work)
    {
        var problem = Assert.ThrowsAny<Problem>(() => { work(); });
        Assert.Equal(key, problem.Key);
        return default!;
    }

    protected static async Task Until(Func<bool> done, string what, int seconds = 20)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); !done(); await Task.Delay(20)) Assert.True(DateTime.UtcNow < end, $"never happened: {what}");
    }

    public virtual void Dispose()
    {
        _vault?.Dispose();
        foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(Root, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>The real time plus days that a test lets pass.</summary>
    public sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead { get; set; }
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Ahead;
    }
}
