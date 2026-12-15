using System.Text;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The conflict editor's model: parsing conflict markers (diff3 with base and plain merge style, labels, several regions, CRLF, no newline at
/// the end, marker-like text inside a region, an unterminated region), composing with every choice, and loading/saving a real conflicted
/// file of a merge (byte order mark kept, the file marked solved).
/// </summary>
public sealed class ConflictTests
{
    private const string Diff3 = """
        eins
        <<<<<<< HEAD
        unser
        ||||||| merged common ancestors
        basis
        =======
        ihr
        >>>>>>> feature/x
        zwei

        """;

    [Fact]
    public void A_diff3_region_is_read_with_its_labels_and_base()
    {
        var file = ConflictService.Parse(Diff3.Replace("\r", ""));

        Assert.Equal("\n", file.LineEnding);
        Assert.True(file.EndsWithLineEnding);
        Assert.Equal(3, file.Blocks.Count);
        Assert.Equal(["eins"], ((CommonBlock)file.Blocks[0]).Lines);
        var region = Assert.IsType<ConflictRegion>(file.Blocks[1]);
        Assert.Equal(["unser"], region.Ours);
        Assert.Equal(["basis"], region.Base!);
        Assert.Equal(["ihr"], region.Theirs);
        Assert.Equal(("HEAD", "merged common ancestors", "feature/x"), (region.OursLabel, region.BaseLabel, region.TheirsLabel));
        Assert.Equal(["zwei"], ((CommonBlock)file.Blocks[2]).Lines);
    }

    [Fact]
    public void Every_choice_composes_the_expected_text()
    {
        var file = ConflictService.Parse(Diff3.Replace("\r", ""));

        Assert.Equal("eins\nunser\nzwei\n", ConflictService.Compose(file, [ConflictChoice.Ours]));
        Assert.Equal("eins\nihr\nzwei\n", ConflictService.Compose(file, [ConflictChoice.Theirs]));
        Assert.Equal("eins\nunser\nihr\nzwei\n", ConflictService.Compose(file, [ConflictChoice.OursThenTheirs]));
        Assert.Equal("eins\nihr\nunser\nzwei\n", ConflictService.Compose(file, [ConflictChoice.TheirsThenOurs]));
        Assert.Equal("eins\nbasis\nzwei\n", ConflictService.Compose(file, [ConflictChoice.Base]));
        Assert.Equal(Diff3.Replace("\r", ""), ConflictService.Compose(file, [ConflictChoice.Unresolved])); // markers back as they were
        Assert.Equal("choices", Assert.Throws<BusinessException>(() => ConflictService.Compose(file, [])).Field);
    }

    [Fact]
    public void The_merge_style_has_no_base_and_refuses_the_base_choice()
    {
        var file = ConflictService.Parse("a\n<<<<<<< ours\nx\n=======\ny\n>>>>>>> theirs\n");
        var region = Assert.Single(file.Regions);
        Assert.Null(region.Base);
        Assert.Equal("", region.BaseLabel);
        Assert.Equal("a\ny\n", ConflictService.Compose(file, [ConflictChoice.Theirs]));
        Assert.Equal("a\n<<<<<<< ours\nx\n=======\ny\n>>>>>>> theirs\n", ConflictService.Compose(file, [ConflictChoice.Unresolved]));
        Assert.Equal("choices", Assert.Throws<BusinessException>(() => ConflictService.Compose(file, [ConflictChoice.Base])).Field);
    }

    [Fact]
    public void Crlf_and_a_missing_newline_at_the_end_survive()
    {
        var text = "kopf\r\n<<<<<<< HEAD\r\nunser\r\n=======\r\nihr\r\n>>>>>>> zweig\r\nende";
        var file = ConflictService.Parse(text);

        Assert.Equal("\r\n", file.LineEnding);
        Assert.False(file.EndsWithLineEnding);
        var region = Assert.Single(file.Regions);
        Assert.Equal(["unser"], region.Ours); // no '\r' inside the lines
        Assert.Equal("zweig", region.TheirsLabel);
        Assert.Equal("kopf\r\nihr\r\nende", ConflictService.Compose(file, [ConflictChoice.Theirs]));
        Assert.Equal(text, ConflictService.Compose(file, [ConflictChoice.Unresolved]));
    }

    [Fact]
    public void Several_regions_take_their_own_choice_and_empty_sides_work()
    {
        var text = "<<<<<<< HEAD\na1\n=======\nb1\n>>>>>>> x\nmitte\n<<<<<<< HEAD\n=======\nb2\nb3\n>>>>>>> x\n<<<<<<< HEAD\na3\n=======\n>>>>>>> x\n";
        var file = ConflictService.Parse(text);

        Assert.Equal(3, file.Regions.Count);
        Assert.Empty(file.Regions[1].Ours);
        Assert.Empty(file.Regions[2].Theirs);
        Assert.Equal("a1\nmitte\nb2\nb3\n", ConflictService.Compose(file, [ConflictChoice.Ours, ConflictChoice.Theirs, ConflictChoice.Theirs]));
        Assert.Equal("", ConflictService.Compose(ConflictService.Parse("<<<<<<< a\n=======\nb\n>>>>>>> c\n"), [ConflictChoice.Ours]));
    }

    [Fact]
    public void Marker_like_text_inside_a_region_and_unterminated_regions_stay_text()
    {
        // a "<<<<<<<" inside ours and "=======" inside theirs are text; eight characters are no marker at all
        var nested = "<<<<<<< HEAD\n<<<<<<< nicht wirklich\n========\nunser\n=======\nihr\n=======\n>>>>>>>> auch nicht\n>>>>>>> x\n";
        var region = Assert.Single(ConflictService.Parse(nested).Regions);
        Assert.Equal(["<<<<<<< nicht wirklich", "========", "unser"], region.Ours);
        Assert.Equal(["ihr", "=======", ">>>>>>>> auch nicht"], region.Theirs);

        var unterminated = "a\n<<<<<<< HEAD\nb\n=======\nc\n";
        var file = ConflictService.Parse(unterminated);
        Assert.Empty(file.Regions);
        Assert.Equal(unterminated, ConflictService.Compose(file, []));
        Assert.False(ConflictService.HasConflictMarkers(unterminated));
        Assert.True(ConflictService.HasConflictMarkers(nested));
        Assert.Empty(ConflictService.Parse("").Blocks);
    }

    [Fact]
    public async Task A_real_merge_conflict_is_loaded_and_saved_with_its_byte_order_mark()
    {
        using var repo = new TestRepo();
        var bom = new UTF8Encoding(true);
        File.WriteAllText(Path.Combine(repo.Root, "a.txt"), "eins\r\nmitte\r\nzwei\r\n", bom);
        repo.Commit("Erster");
        await GitService.CreateBranchAsync(repo.Root, "zweig", "", checkout: true);
        File.WriteAllText(Path.Combine(repo.Root, "a.txt"), "eins\r\nihr\r\nzwei\r\n", bom);
        repo.Commit("Zweig");
        await GitService.CheckoutAsync(repo.Root, "main");
        File.WriteAllText(Path.Combine(repo.Root, "a.txt"), "eins\r\nunser\r\nzwei\r\n", bom);
        repo.Commit("Haupt");
        Assert.True((await GitService.MergeAsync(repo.Root, new MergeRequest("zweig"))).HasConflicts);

        var file = await ConflictService.LoadAsync(repo.Root, "a.txt");
        Assert.Equal("\r\n", file.LineEnding);
        var region = Assert.Single(file.Regions);
        Assert.Equal(["unser"], region.Ours);
        Assert.Equal(["mitte"], region.Base!);
        Assert.Equal(["ihr"], region.Theirs);
        Assert.Equal(("HEAD", "zweig"), (region.OursLabel, region.TheirsLabel));
        Assert.Equal(["eins"], ((CommonBlock)file.Blocks[0]).Lines);

        await ConflictService.SaveResolvedAsync(repo.Root, "a.txt", ConflictService.Compose(file, [ConflictChoice.OursThenTheirs]));
        var bytes = File.ReadAllBytes(Path.Combine(repo.Root, "a.txt"));
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal("eins\r\nunser\r\nihr\r\nzwei\r\n", Encoding.UTF8.GetString(bytes[3..]));
        var status = repo.Status();
        Assert.Empty(status.Conflicted);
        Assert.Equal(RepositoryOperation.Merge, status.Operation);

        Assert.Equal("path", (await Assert.ThrowsAsync<BusinessException>(() => ConflictService.LoadAsync(repo.Root, "../draußen.txt"))).Field);
        Assert.Equal("path", (await Assert.ThrowsAsync<BusinessException>(() => ConflictService.LoadAsync(repo.Root, "gibts-nicht.txt"))).Field);
    }
}
