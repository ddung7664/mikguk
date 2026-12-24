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

        // TOP 10 리스트 요청 시 보컬로이드 지식 DB 샘플링 회귀 테스트
        var topCtx = repo.BuildKnowledgeContext("미쿠야 니가 생각하는 최고의 보카로 곡 top 10 리스트 만들어줘.");
        Assert.Contains("작곡:", topCtx);
        Assert.Contains("반드시 아래 목록에 있는 곡과 작곡가 짝만", topCtx);

        // 카사네 테토 공식 나이(31세) 및 단축 호칭('테토') 매칭 회귀 테스트
        var tetoCtx = repo.BuildKnowledgeContext("믹국아 테토는 몇살이야!");
        Assert.Contains("31세", tetoCtx);
        Assert.Contains("15.5세", tetoCtx);
        Assert.Contains("카사네 테토 공식 나이", tetoCtx);

        // 일반 일상 발화의 '미쿠야' 호명은 Miku 프로필 과주입 금지, 본인 나이 질문엔 16세 주입
        Assert.Equal(string.Empty, repo.BuildKnowledgeContext("미쿠야 오늘 점심 뭐 먹지?"));
        var mikuAgeCtx = repo.BuildKnowledgeContext("믹국아 너 나이 몇살이야?");
        Assert.Contains("16세", mikuAgeCtx);

        // 메이코/카이토/구미 한글 단축 표기 매칭 + '구미 날씨' 지역명 오탐 방지
        var koAliasCtx = repo.BuildKnowledgeContext("메이코랑 카이토랑 구미는 어디 소속이야?");
        Assert.Contains("MEIKO", koAliasCtx);
        Assert.Contains("KAITO", koAliasCtx);
        Assert.Contains("GUMI", koAliasCtx);
        Assert.Equal(string.Empty, repo.BuildKnowledgeContext("믹국아 오늘 구미 날씨 어때?"));

        // 미등록 곡 질문 시 환각 방지 가드 주입 회귀 테스트
        var unknownCtx = repo.BuildKnowledgeContext("미쿠야 오렌지 로드란 곡이 뭐니 첨들어보는데");
        Assert.Contains("보컬로이드 지식 확인 주의", unknownCtx);
        Assert.Contains("절대 추측·지어내지 말고", unknownCtx);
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
