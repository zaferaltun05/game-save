using System.Text;

namespace GameSave.Tests;

public sealed class DiffTests : Place
{
    [Fact]
    public void Added_removed_changed_moved_and_same_files_are_told_apart()
    {
        Write("same", "s");
        Write("changed", "1");
        Write("removed", "r");
        Write("old name", "moved content");
        var game = AddGame();
        var a = Backup(game);
        Write("changed", "123");
        File.Delete(At("removed"));
        File.Move(At("old name"), At("yeni ad"));
        Write("added", "a");
        var b = Backup(game);

        var result = Vault.Compare(a.Id, b.Id);
        Assert.Equal((1, 1, 1, 1, 1), (result.Added, result.Removed, result.Changed, result.Moved, result.Same));
        Assert.Equal("old name", result.Files.Single(f => f.Change == Change.Moved).MovedFrom);
        Assert.Equal(new FileChange("changed", Change.Changed, 1, 3), result.Files.Single(f => f.Change == Change.Changed));
        Assert.Equal(2, result.ByteDifference);
        Assert.Equal(Change.Same, result.Files[^1].Change);

        var back = Vault.Compare(b.Id, a.Id);
        Assert.Equal((1, 1, -2L), (back.Added, back.Removed, back.ByteDifference));
        File.Delete(At("added"));
        Assert.Equal(1, Vault.Compare(b.Id, null).Removed);
    }

    [Fact]
    public void Snapshots_of_different_games_are_not_compared()
    {
        Write("a", "1");
        var a = Backup(AddGame());
        var folder = Directory.CreateDirectory(Path.Combine(Root, "second")).FullName;
        File.WriteAllText(Path.Combine(folder, "a"), "1");
        var b = Backup(Vault.AddGame(new GameInput("Second", "", "", folder)));
        Refused("otherGame", () => Vault.Compare(a.Id, b.Id));
        Refused("notFound", () => Vault.Compare(a.Id, "snap-nothing"));
    }

    private static string Show(FileComparison c) => string.Join('|', c.Lines.Select(l => $"{l.Kind}{l.Text}"));

    [Fact]
    public void Text_shows_the_changed_lines_with_their_numbers()
    {
        var old = "hero=Işıl\nlevel=42\nzone=Citadel\ngold=5\n"u8.ToArray();
        var now = "hero=Işıl\r\nlevel=43\r\nzone=Citadel\r\ngold=5\r\nnew=1\r\n"u8.ToArray();
        var result = Differ.CompareContent("a", old, now);
        Assert.True(result.IsText);
        Assert.Equal(" hero=Işıl|-level=42|+level=43| zone=Citadel| gold=5|+new=1", Show(result));
        Assert.Equal((2, null), (result.Lines[1].OldNumber, result.Lines[1].NewNumber));
        Assert.Equal((null, 5), (result.Lines[^1].OldNumber, result.Lines[^1].NewNumber));
    }

    [Fact]
    public void Random_texts_can_be_rebuilt_from_their_difference()
    {
        var random = new Random(9);
        for (var round = 0; round < 300; round += 1)
        {
            string[] Make() => Enumerable.Range(0, random.Next(0, 14)).Select(_ => $"{random.Next(4)}").ToArray();
            var (a, b) = (Make(), Make());
            // Short texts are shown completely, because three lines around every change are enough here or nothing changed.
            var result = Differ.CompareContent("x", Encoding.UTF8.GetBytes(string.Join('\n', a)), Encoding.UTF8.GetBytes(string.Join('\n', b)));
            foreach (var line in result.Lines)
            {
                if (line.OldNumber is { } o) Assert.Equal(a[o - 1], line.Text);
                if (line.NewNumber is { } n) Assert.Equal(b[n - 1], line.Text);
            }
            Assert.Equal(a.Length - result.Lines.Count(l => l.Kind == '-'), b.Length - result.Lines.Count(l => l.Kind == '+'));
        }
    }

    [Fact]
    public void Binary_files_show_how_much_and_where()
    {
        var result = Differ.CompareContent("a", [0, 1, 2, 3], [0, 1, 9, 3, 4, 5]);
        Assert.Equal((false, 3L, 2L), (result.IsText, result.DifferentBytes, result.FirstDifference));
        Assert.Empty(result.Lines);
    }

    [Fact]
    public void A_huge_text_is_shortened_instead_of_blocking()
    {
        var old = Encoding.UTF8.GetBytes(string.Join('\n', Enumerable.Range(0, 30_000).Select(n => $"a{n}")));
        var now = Encoding.UTF8.GetBytes(string.Join('\n', Enumerable.Range(0, 30_000).Select(n => $"b{n}")));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = Differ.CompareContent("a", old, now);
        Assert.True(result.Shortened);
        Assert.Equal(400, result.Lines.Count);
        Assert.True(watch.ElapsedMilliseconds < 2000);
    }

    [Fact]
    public async Task The_inside_of_a_file_is_compared_with_the_folder_and_never_outside_of_it()
    {
        Write("slot.sav", "level=1");
        var a = Backup(AddGame());
        Write("slot.sav", "level=2");
        Assert.Equal("-level=1|+level=2", Show(await Vault.CompareFileAsync(a.Id, null, "slot.sav")));
        File.WriteAllText(Path.Combine(Root, "secret.txt"), "secret");
        Assert.Equal("unsafePath", (await Assert.ThrowsAnyAsync<Problem>(() => Vault.CompareFileAsync(a.Id, null, "../../secret.txt"))).Key);
    }
}
