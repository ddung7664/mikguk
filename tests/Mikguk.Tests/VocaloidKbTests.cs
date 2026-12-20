// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Mikguk.Core.Knowledge;
using Mikguk.Core.Memory;

namespace Mikguk.Tests;

public sealed class VocaloidKbTests : IDisposable
{
    private readonly string _tempDir;

    public VocaloidKbTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mikguk_vkb_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void Seeder_PopulatesAllFiveTablesAndSupportsFtsMatching()
    {
        var dbPath = Path.Combine(_tempDir, "vocaloid_kb.db");
        using var repo = new VocaloidKnowledgeRepository(dbPath, readOnly: false);
        VocaloidKbSeeder.SeedAll(repo);

        var stats = repo.GetStats();
        Assert.True(stats.Songs >= 20);
        Assert.True(stats.Producers >= 20);
        Assert.True(stats.Characters >= 12);
        Assert.True(stats.EventsMedia >= 8);
        Assert.True(stats.LoreFacts >= 8);

        // 1:1 고정 쌍 직접 매칭
        var hits = repo.SearchSongs("고스트 룰");
        Assert.Contains(hits, s => s.Producer == "DECO*27" && s.ToFactLine().Contains("DECO*27"));

        // 별칭·로어·캐릭터 매칭
        var ctx = repo.BuildKnowledgeContext("하치랑 카사네 테토랑 대파 밈 알려줘");
        Assert.Contains("요네즈 켄시", ctx);
        Assert.Contains("파생/타 엔진", ctx);
        Assert.Contains("UTAU", ctx);
        Assert.Contains("2차 창작", ctx);

        // 떨어진 어순의 추천 질문 회귀 테스트 ("보컬로이드곡 제목과 작곡가 하나만 추천해줘")
        var recCtx = repo.BuildKnowledgeContext("미쿠야 보컬로이드곡 제목과 작곡가 하나만 추천해줘");
        Assert.Contains("작곡:", recCtx);
        Assert.Contains("반드시 아래 목록에 있는 곡과 작곡가 짝만", recCtx);

        // 2글자 곡명('멜트') LIKE 보완 및 분위기/설명 주입 회귀 테스트
        var meltCtx = repo.BuildKnowledgeContext("믹국아 멜트는 어떤 노래야?");
        Assert.Contains("멜트", meltCtx);
        Assert.Contains("ryo (supercell)", meltCtx);
        Assert.Contains("니코니코 동화", meltCtx);
    }

    [Fact]
    public void SampleDiverseSongs_ExcludesPreviousTitlesAndWeightsSeason()
    {
        var dbPath = Path.Combine(_tempDir, "vocaloid_kb.db");
        using var repo = new VocaloidKnowledgeRepository(dbPath, readOnly: false);
        VocaloidKbSeeder.SeedAll(repo);

        var sample = repo.SampleDiverseSongs(
            count: 5,
            excludeTitles: ["멜트", "천본앵"],
            seasonHint: "겨울",
            rng: new Random(42));

        Assert.Equal(5, sample.Count);
        Assert.DoesNotContain(sample, s => s.TitleKo == "멜트" || s.TitleKo == "천본앵");
    }

    [Fact]
    public void VocaDbCollector_MapsApiItemCleanly()
    {
        var item = new VocaDbSongItem
        {
            Id = 12345,
            Name = "テスト曲",
            ArtistString = "DECO*27 feat. Hatsune Miku",
            PublishDate = "2021-03-09T00:00:00",
            Names =
            [
                new VocaDbLocalizedName { Language = "Japanese", Value = "テスト曲" },
                new VocaDbLocalizedName { Language = "English", Value = "Test Song" },
                new VocaDbLocalizedName { Language = "Romaji", Value = "Tesuto Kyoku" },
                new VocaDbLocalizedName { Language = "Unspecified", Value = "테스트 곡" },
            ],
            Tags =
            [
                new VocaDbTagUsage { Tag = new VocaDbTag { Name = "winter" }, Count = 5 },
                new VocaDbTagUsage { Tag = new VocaDbTag { Name = "happy" }, Count = 4 },
            ],
        };

        var mapped = VocaDbCollector.MapItem(item);
        Assert.NotNull(mapped);
        Assert.Equal(12345, mapped!.VocaDbId);
        Assert.Equal("테스트 곡", mapped.TitleKo);
        Assert.Equal("DECO*27", mapped.Producer);
        Assert.Equal("Hatsune Miku", mapped.Vocalists);
        Assert.Equal(2021, mapped.ReleaseYear);
        Assert.Contains("겨울", mapped.SeasonTags);
        Assert.Contains("밝음", mapped.MoodTags);
    }

    [Fact]
    public void BuiltVocaloidKb_ReadOnlyQueryAndDiversitySamplingWork()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "memory", "vocaloid_kb.db")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var dbPath = Path.Combine(dir!.FullName, "memory", "vocaloid_kb.db");
        using var repo = new VocaloidKnowledgeRepository(dbPath, readOnly: true);
        var stats = repo.GetStats();
        Assert.True(stats.Songs >= 1000, $"Expected >=1000 songs, got {stats.Songs}");

        var s1 = repo.SampleDiverseSongs(4, rng: new Random(1));
        var s2 = repo.SampleDiverseSongs(4, excludeTitles: s1.Select(x => x.TitleJa).ToList(), rng: new Random(2));
        Assert.Equal(4, s1.Count);
        Assert.Equal(4, s2.Count);
    }
}
