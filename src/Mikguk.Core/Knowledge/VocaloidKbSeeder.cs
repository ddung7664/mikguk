// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Mikguk.Core.Memory;

namespace Mikguk.Core.Knowledge;

/// <summary>
/// 공식 프로필·크립톤 6인방·파생/타 엔진·주요 이벤트/미디어·대표 작곡가·2차 창작 구분 로어 시더.
/// </summary>
public static class VocaloidKbSeeder
{
    public static void SeedAll(VocaloidKnowledgeRepository repo)
    {
        SeedCharacters(repo);
        SeedEventsMedia(repo);
        SeedLoreFacts(repo);
        SeedProducers(repo);
        SeedClassicSongs(repo);
    }

    private static void SeedCharacters(VocaloidKnowledgeRepository repo)
    {
        (string Name, string Affiliation, string Engine, bool Crypton, string Notes)[] chars =
        [
            ("하츠네 미쿠", "크립톤 퓨처 미디어 (CV01)", "VOCALOID2~4X / Piapro Studio NT", true, "2007년 8월 31일 출시. 성우 후지타 사키. 16세, 158cm, 42kg, 이미지 컬러 #39C5BB."),
            ("카가미네 린", "크립톤 퓨처 미디어 (CV02)", "VOCALOID2~4X / Piapro Studio NT", true, "2007년 12월 27일 출시. 성우 시모다 아사미. 거울상 콘셉트로 렌과 공식적으로 남매가 아님."),
            ("카가미네 렌", "크립톤 퓨처 미디어 (CV02)", "VOCALOID2~4X / Piapro Studio NT", true, "2007년 12월 27일 출시. 성우 시모다 아사미. 린과 공식적으로 '동일한 존재의 거울상' 설정."),
            ("메구리네 루카", "크립톤 퓨처 미디어 (CV03)", "VOCALOID2~4X / Piapro Studio NT", true, "2009년 1월 30일 출시. 성우 아사카와 유. 일본어/영어 바이링구얼. 20세 설정."),
            ("MEIKO", "크립톤 퓨처 미디어", "VOCALOID1~3 / Piapro Studio NT", true, "2004년 11월 5일 출시. 성우 하이고 메이코. 크립톤 최초의 일본어 보컬로이드."),
            ("KAITO", "크립톤 퓨처 미디어", "VOCALOID1~3 / Piapro Studio NT", true, "2006년 2월 17일 출시. 성우 후가 나오토. 크립톤 남성 보컬로이드."),
            ("카사네 테토", "TWINDRILL / AHS", "UTAU / Synthesizer V AI", false, "2008년 만우절 낚시로 탄생한 파생 캐릭터. 공식 보컬로이드나 크립톤 소속이 아니며 2023년 Synthesizer V AI 출시."),
            ("아키타 네루", "파생 캐릭터 (팬메이드)", "공식 음성 라이브러리 없음", false, "미쿠·린 음성을 피치 조절해 사용하는 2차 창작 캐릭터. 공식 크립톤 캐릭터가 아님."),
            ("요와네 하쿠", "파생 캐릭터 (팬메이드)", "공식 음성 라이브러리 없음", false, "미쿠 음성을 낮춰 사용하는 2차 창작 캐릭터. 공식 크립톤 캐릭터가 아님."),
            ("GUMI", "인터넷사 (INTERNET Co., Ltd.)", "VOCALOID2~6 / Synthesizer V", false, "성우 나카지마 메구미. 크립톤이 아닌 인터넷사 소속."),
            ("IA", "1st PLACE", "VOCALOID3 / CeVIO AI", false, "성우 Lia. 크립톤이 아닌 1st PLACE 소속."),
            ("카후", "KAMITSUBAKI STUDIO", "CeVIO AI", false, "가수 카후의 음성 기반 CeVIO AI 라이브러리. 보컬로이드가 아님."),
        ];
        foreach (var c in chars)
            repo.UpsertCharacter(c.Name, c.Affiliation, c.Engine, c.Crypton, c.Notes);
    }

    private static void SeedEventsMedia(VocaloidKnowledgeRepository repo)
    {
        (string Name, string Category, string Description)[] events =
        [
            ("매지컬 미라이", "라이브·전시회", "2013년부터 매년 여름 일본에서 개최되는 하츠네 미쿠 공식 대규모 라이브 콘서트 및 창작 전시 이벤트."),
            ("MIKU EXPO", "월드 투어", "크립톤 퓨처 미디어가 주최하는 하츠네 미쿠 글로벌 투어 콘서트 시리즈 (미주·유럽·아시아 등)."),
            ("스노우 미쿠", "공식 마스코트", "2010년 삿포로 눈축제를 계기로 탄생한 겨울·홋카이도 응원 공식 캐릭터. 매년 의상 공모전 개최."),
            ("사쿠라 미쿠", "공식 파생 디자인", "봄과 벚꽃을 모티브로 한 공식 분홍색 테마 하츠네 미쿠."),
            ("레이싱 미쿠", "공식 스폰서", "GOODSMILE RACING의 SUPER GT GT300 클래스 공식 서포터 캐릭터. 매년 디자이너가 교체됨."),
            ("프로젝트 디바", "리듬 게임", "SEGA가 제작·배급한 하츠네 미쿠 대표 리듬 게임 시리즈 (PSP/PS3/PS4/Switch/PC)."),
            ("프로젝트 세카이", "모바일 리듬 게임", "SEGA·Colorful Palette가 제작한 '프로젝트 세카이 컬러풀 스테이지! feat. 하츠네 미쿠' (약칭 프로세카)."),
            ("미쿠 심포니", "오케스트라 콘서트", "하츠네 미쿠 및 크립톤 캐릭터 대표곡을 풀 오케스트라로 연주하는 공식 콘서트 시리즈."),
        ];
        foreach (var e in events)
            repo.UpsertEventMedia(e.Name, e.Category, e.Description);
    }

    private static void SeedLoreFacts(VocaloidKnowledgeRepository repo)
    {
        (string Topic, bool IsOfficial, string Fact, string Mistake)[] facts =
        [
            ("하츠네 미쿠 공식 프로필", true, "성우 후지타 사키, 개발사 크립톤 퓨처 미디어, CV01, 2007-08-31 출시, 16세, 158cm, 42kg, 이미지 컬러 #39C5BB.", "크립톤 외 회사 제작 또는 세가(SEGA) 제작 캐릭터로 착각"),
            ("하츠네 미쿠 대파 밈", false, "대파(네기)는 2차 창작 'Ievan Polkka' 플래시 애니메이션에서 유행한 비공식 밈이다.", "대파를 크립톤 초기 공식 설정으로 오해"),
            ("하츠네 미쿠 엔진 변천사", true, "VOCALOID2(2007) → Append(2010) → V3(2013) → V4X(2016) → Piapro Studio NT(2020) → NT v2(2024).", "VOCALOID5/6로 정식 출시되었다고 오해"),
            ("카가미네 린·렌 관계", true, "공식 설정은 '동일한 존재의 거울상'이며, 쌍둥이/남매는 2차 창작에서 널리 쓰이는 해석이다.", "공식적으로 쌍둥이 남매라고 단정"),
            ("카사네 테토 소속", true, "카사네 테토는 2008년 만우절 장난으로 탄생한 UTAU·Synthesizer V AI 라이브러리이며 공식 보컬로이드가 아니다.", "테토를 크립톤 6인방이나 보컬로이드로 분류"),
            ("하치와 요네즈 켄시", true, "보컬로이드 프로듀서 '하치(ハチ)'와 싱어송라이터 '요네즈 켄시'는 동일 인물이다.", "별개 작곡가로 혼동"),
            ("하츠네 미쿠 이름의 유래", true, "'처음(初)의 소리(音), 미래(ミク)'에서 온 '미래에서 온 첫 번째 소리'라는 뜻.", "단순히 숫자 39(미쿠)에서만 유래했다고 오해"),
            ("미쿠의 날 (3월 9일)", false, "숫자 3(미)·9(쿠) 고로아와세로 팬들이 기념하는 비공식 기념일(공식 생일은 8월 31일).", "3월 9일을 공식 생일로 착각"),
        ];
        foreach (var f in facts)
            repo.UpsertLoreFact(f.Topic, f.IsOfficial, f.Fact, f.Mistake);
    }

    private static void SeedProducers(VocaloidKnowledgeRepository repo)
    {
        (string Name, string Aliases, string Notable, string Notes)[] producers =
        [
            ("ryo (supercell)", "ryo, supercell", "멜트, 월드 이즈 마인, 블랙★록 슈터, ODDS&ENDS", "초기 보컬로이드 붐을 이끈 전설적 프로듀서."),
            ("하치", "ハチ, 요네즈 켄시, Kenshi Yonezu", "마트료시카, 모래의 행성, 도넛 홀, 판다 히어로", "싱어송라이터 요네즈 켄시의 보컬로이드 명의."),
            ("wowaka", "히토리, 히토리에", "롤링 걸, 언해피 리플레인, 월즈 엔드 댄스홀, 안논 마더구스", "질주감 있는 록 사운드의 거장. 2019년 별세."),
            ("DECO*27", "데코27", "모자이크 롤, 고스트 룰, 뱀파이어, 래빗 홀, 망상감상대상연맹", "장기간 최정상급 인기를 유지 중인 히트메이커."),
            ("PinocchioP", "피노키오피, ピノキオピー", "신 같네, 느릿느릿, 아니, 논브레스 오블리주, 전생사과", "풍자와 따뜻한 인간미를 겸비한 작곡가 겸 일러스트레이터."),
            ("kz (livetune)", "kz, livetune", "Tell Your World, Packaged, Last Night Good Night", "일렉트로니카·팝 계열 대표 프로듀서."),
            ("Oster Project", "OSTER project", "미라클 페인트, 사랑색 병동, Alice in Musicland", "재즈·스윙·뮤지컬풍의 다재다능한 프로듀서."),
            ("Mitchie M", "미치엠", "FREELY TOMORROW, 비바해피, 어게이스트", "인간과 구분하기 어려울 정도의 정교한 조교로 유명."),
            ("doriko", "도리코", "로미오와 신데렐라, 가희에 형태는 없지만", "서정적이고 드라마틱한 멜로디의 초기 대표 작곡가."),
            ("쿠로우사P", "黒うさP, WhiteFlame", "천본앵, 칸타렐라", "화풍·고전풍 명곡으로 유명한 프로듀서."),
            ("유유P", "Yuyoyuppe", "Palette, Hope", "하드록·스크리모·메탈 계열 대표 프로듀서."),
            ("ジミーサムP", "JimmyThumb-P", "from Y to Y, No Logic, Calc.", "섬세한 감정선의 록 발라드 명곡 다수."),
            ("Giga", "기가, GigaP", "劣等上等, CH4NGE, Gimme×Gimme", "EDM·트랩 기반 강렬한 사운드의 프로듀서."),
            ("Kanaria", "카나리아", "KING, 엔비 베이비, 요이도레 시라즈", "중독성 있는 짧은 단문 훅으로 대히트."),
            ("Ayase", "아야세, YOASOBI", "유령도쿄, 라스트 리조트, 시니컬 나이트 플랜", "YOASOBI의 작곡가이기도 한 보컬로이드 P."),
            ("n-buna", "나부나, 요루시카", "투명 엘레지, 우미유리 해저담, 요아케와 호타루", "밴드 요루시카의 작곡가."),
            ("kemu", "호리에 쇼타", "인생 리셋 버튼, 육조 년과 하룻밤 이야기", "질주감 있는 스토리 시리즈로 큰 인기."),
            ("40mP", "40미터P", "꼭두각시 피에로, 연애재판, 토리노코 시티", "따뜻하고 청량한 밴드 사운드의 대표 P."),
            ("Junky", "정키", "멜랑콜릭, 해피 신디사이저(협력)", "밝고 귀여운 팝·록 감성의 작곡가."),
            ("EasyPop", "이지팝", "해피 신디사이저", "신나는 댄스 팝 명곡 제작자."),
        ];
        foreach (var p in producers)
            repo.UpsertProducer(p.Name, p.Aliases, p.Notable, p.Notes);
    }

    private static void SeedClassicSongs(VocaloidKnowledgeRepository repo)
    {
        var songs = new VocaloidSongFact[]
        {
            new(0, null, "멜트", "メルト", "Melt", "메루토", "ryo (supercell)", "하츠네 미쿠", 2007, "밝음,설렘,사랑", "봄,여름", "니코니코 동화 보컬로이드 대유행의 기점."),
            new(0, null, "월드 이즈 마인", "ワールドイズマイン", "World is Mine", "월이즈", "ryo (supercell)", "하츠네 미쿠", 2008, "활기,장난,자신감", "", "미쿠 대표 공주님 콘셉트 명곡."),
            new(0, null, "천본앵", "千本桜", "Senbonzakura", "센본자쿠라", "쿠로우사P", "하츠네 미쿠", 2011, "신남,웅장,화풍", "봄", "폭넓은 대중성을 얻은 대표곡."),
            new(0, null, "Tell Your World", "Tell Your World", "Tell Your World", "텔유어월드", "kz (livetune)", "하츠네 미쿠", 2011, "희망,감동,밝음", "", "Google Chrome CM 타이업 공식 명곡."),
            new(0, null, "롤링 걸", "ローリンガール", "Rolling Girl", "로링걸", "wowaka", "하츠네 미쿠", 2010, "격정,질주,진지", "", "피아노 리프와 질주감이 상징적인 명곡."),
            new(0, null, "고스트 룰", "ゴーストルール", "Ghost Rule", "고스트룰", "DECO*27", "하츠네 미쿠", 2016, "격정,록,강렬", "", "DECO*27의 대표 록 넘버."),
            new(0, null, "뱀파이어", "ヴァンパイア", "The Vampire", "반파이어", "DECO*27", "하츠네 미쿠", 2021, "신남,장난,팝", "할로윈,가을", "글로벌 대히트 팝 넘버."),
            new(0, null, "모래의 행성", "砂の惑星", "Sand Planet", "스나노와쿠세이", "하치", "하츠네 미쿠", 2017, "진지,힙합,웅장", "여름", "매지컬 미라이 2017 공식 테마곡."),
            new(0, null, "신 같네", "神っぽいな", "God-ish", "카밋포이나", "PinocchioP", "하츠네 미쿠", 2021, "풍자,중독,장난", "", "강렬한 풍자와 중독적인 훅."),
            new(0, null, "미라클 페인트", "ミラクルペイント", "Miracle Paint", "미라클페인트", "Oster Project", "하츠네 미쿠", 2007, "밝음,재즈,우아", "", "초기 재즈풍 대표곡."),
            new(0, null, "로미오와 신데렐라", "ロミオとシンデレラ", "Romeo and Cinderella", "로미신데", "doriko", "하츠네 미쿠", 2009, "설렘,드라마틱", "", "동화 모티브의 초기 명곡."),
            new(0, null, "꼭두각시 피에로", "からくりピエロ", "Karakuri Pierrot", "카라쿠리피에로", "40mP", "하츠네 미쿠", 2011, "서정,아련,밴드", "비,가을", "감성적인 밴드 사운드 대표곡."),
            new(0, null, "FREELY TOMORROW", "FREELY TOMORROW", "FREELY TOMORROW", "프릴리투모로우", "Mitchie M", "하츠네 미쿠", 2011, "밝음,팝,상쾌", "", "자연스러운 조교로 큰 화제를 모은 곡."),
            new(0, null, "from Y to Y", "from Y to Y", "from Y to Y", "", "ジミーサムP", "하츠네 미쿠", 2009, "감동,아련,발라드", "", "이별과 그리움을 그린 발라드 명곡."),
            new(0, null, "스노우 Fairy Story", "Snow Fairy Story", "Snow Fairy Story", "스노우페어리스토리", "40mP", "하츠네 미쿠", 2015, "따뜻함,포근,설렘", "겨울", "스노우 미쿠 2015 공식 테마곡."),
            new(0, null, "해피 신디사이저", "ハッピーシンセサイザ", "Happy Synthesizer", "해피신디", "EasyPop", "메구리네 루카, GUMI", 2010, "밝음,신남,댄스", "", "루카·GUMI 듀엣 댄스 팝 명곡."),
            new(0, null, "더블 래리어트", "ダブルラリアット", "Double Lariat", "더블래리어트", "Agoaniki", "메구리네 루카", 2009, "진지,희망,록", "", "루카의 대표 솔로 명곡."),
            new(0, null, "열등상등", "劣等上等", "Bring It On", "렛토조토", "Giga", "카가미네 린, 카가미네 렌", 2018, "강렬,신남,EDM", "", "매지컬 미라이 2018 린·렌 10주년 테마곡."),
            new(0, null, "소실", "初音ミクの消失", "The Disappearance of Hatsune Miku", "하츠네 미쿠의 소실", "cosMo@폭주P", "하츠네 미쿠", 2008, "격정,슬픔,초고속", "", "초고속 랩/보컬로 유명한 전설적 곡."),
            new(0, null, "사쿠라노아메", "桜ノ雨", "Cherry Blossom Rain", "벚꽃의 비", "halyosy", "하츠네 미쿠", 2008, "감동,아련,합창", "봄", "졸업 시즌 대표 명곡."),
        };
        repo.UpsertSongsBatch(songs);
    }
}
