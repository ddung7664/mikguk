# Mikguk (.NET 11 AI Companion & Discord Bot)

**C# (.NET 11, NetCord, AOT 호환 코어)** 기반의 장기기억 AI 동반자 및 24/7 디스코드 봇입니다.  
3계층 SQLite 장기기억(FTS5 + SIMD 코사인 RRF), PAD 감정·신뢰도 모델, 보컬로이드 지식 DB, `llama.cpp` 라우터 제어, SearXNG 웹 검색을 단일 솔루션으로 제공합니다.

## 주요 기능

- **.NET 11 네이티브 아키텍처**: `Mikguk.Core` (`IsAotCompatible=true`), `Mikguk.Discord` (`NetCord` + Generic Host), `Mikguk.Cli` (`Spectre.Console`)
- **3계층 SQLite 장기기억**: 전역 자기 DB(`miku_self.db`), 전역 유저 관계 DB(`global_users/{uid}.db`), 공간별 대화 DB(`guilds/{gid}/users/{uid}.db`, `guilds/{gid}/shared.db`, `dm/users/{uid}.db`)
- **하이브리드 검색 & 만료 필터**: FTS5 `trigram` + `TensorPrimitives.CosineSimilarity` RRF 융합, 상대 시점·일시적 상태 사실 자동 만료(`IsStaleTemporaryFact`)
- **채널 공용 맥락 + 개인 요약 분리**: 같은 채널 내 모든 멤버의 최근 대화를 공유 히스토리로 유지하면서, 백그라운드 요약은 개인별·교차 화자 오염 차단 가드로 처리
- **`llama.cpp` 라우터 제어**: 채팅 모델과 임베딩 모델(`EMBEDDING_MODEL`) 동기 동시 적재/언로드, 적재 폴링, 실패 시 자동 롤백
- **보안 & RLHF/DPO 로깅**: `[GeneratedRegex]` 기반 인젝션·유출 방어, 비마스터 `"마스터"` 출력 자동 교정, JSONL + SQLite `raw_logs.feedback_flag` 동기 기록

## 프로젝트 구조

```text
Mikguk.sln
├── src/
│   ├── Mikguk.Core/         # 공통 코어 (IsAotCompatible=true)
│   ├── Mikguk.Discord/      # 24/7 디스코드 봇 (NetCord + Generic Host)
│   └── Mikguk.Cli/          # 로컬 콘솔 UI (Spectre.Console)
├── tests/
│   └── Mikguk.Tests/        # xUnit 테스트 (33/33)
├── config/                  # 페르소나·도구 정책 YAML 템플릿
├── data/seeds/              # 엔진 규격 참고용 합성 학습 시드 예시 (JSONL)
├── deploy/searxng/          # 셀프호스팅 SearXNG Docker Compose 설정
└── docs/
    ├── ARCHITECTURE.md
    ├── DEPLOYMENT.md
    └── MODELS.md
```

## AI 모델 요구사항

이 프로젝트는 하츠네 미쿠 페르소나에 맞춘 전용 파인튜닝 모델(12B/E4B)과 한국어 임베딩 모델(`KURE-v1`)을 기준으로 설계되었습니다.

- **작성자의 전용 파인튜닝 모델은 비공개**이며 본 저장소에 포함·배포되지 않습니다.
- **범용 OpenAI 호환 모델(Gemma, Qwen, Llama 등)** 로도 `.env`의 `DISCORD_LLM_BASE_URL` / `DISCORD_LLM_MODEL`만 설정하면 바로 실행할 수 있습니다.
- 출력 규격(감정 태그, JSON 요약), `llama.cpp` 라우터 구성, 임베딩 모델 선택 및 폴백 동작은 [docs/MODELS.md](docs/MODELS.md)를 참고하세요.

## 빠른 시작

```bash
# 1) 환경변수 설정
cp .env.example .env
# .env에 DISCORD_BOT_TOKEN, MASTER_DISCORD_ID, LLM 엔드포인트 입력

# 2) config/persona_discord.yaml의 discord_id / username 수정

# 3) 빌드 및 테스트
dotnet test Mikguk.sln -c Release

# 4) (선택) SearXNG 검색 엔진 실행
cd deploy/searxng && docker compose up -d

# 5) 디스코드 봇 실행
dotnet run --project src/Mikguk.Discord -c Release -- --root .
```

## 마스터 전용 슬래시 명령어 (9종)

| 명령어 | 설명 |
| :--- | :--- |
| `/미쿠상태 [member]` | 채널 모드·전원/모델 상태·멤버 감정(PAD)/신뢰도/기억 통계 |
| `/미쿠기억조회 [member] [limit] [includeShared]` | 에피소드·사실/메모·서버 공용 기억 조회 |
| `/미쿠기억초기화 [member] [includeGlobal]` | 유저 공간 기억 DB (및 선택 시 전역 관계) 초기화 |
| `/미쿠피드백 <flag> [note] [chosen] [messageId]` | RLHF/DPO `good`/`bad` 기록 (JSONL + SQLite 동기화) |
| `/미쿠차단 [action] [member]` | 유저 차단/해제/목록 관리 |
| `/미쿠전원 [state] [model]` | 채팅+임베딩 모델 동시 적재/언로드/상태 조회 |
| `/미쿠모델 [modelId]` | 모델 전환(`pulse`/`e4b`/`toggle`)·폴링·실패 시 롤백 |
| `/미쿠호출모드 [mode]` | `on`(호출전용) / `off`(자유참여) / `status`(인식 별명) |
| `/미쿠도움말` | 명령어 안내 |

## 라이선스 및 안내

- **소스 코드 라이선스**: **GNU Affero General Public License v3.0 (`AGPL-3.0-or-later`)** — 자세한 전문은 [LICENSE](LICENSE)를 참고하세요.
- **캐릭터/설정 안내**: 기본 페르소나 템플릿(`config/persona*.yaml`)은 비상업적 팬 프로젝트용 예시이며, **Hatsune Miku(하츠네 미쿠)** 는 Crypton Future Media, Inc.의 캐릭터입니다. `config/` YAML을 수정해 다른 캐릭터로 자유롭게 교체해 사용할 수 있습니다.
