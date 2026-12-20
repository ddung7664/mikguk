# 아키텍처 개요

## 1. 솔루션 구성

| 프로젝트 | 역할 | 비고 |
| :--- | :--- | :--- |
| `src/Mikguk.Core` | 설정·로컬라이징·보안·추론·라우터·장기기억·요약·도구·지식 DB | `net11.0`, `IsAotCompatible=true`, `System.Text.Json` 소스 제너레이터 |
| `src/Mikguk.Discord` | 24/7 디스코드 봇 (`NetCord` + Generic Host) | 9종 슬래시 명령어, 채널별 순차 큐, 상태메시지 감시, 백그라운드 요약/날씨 워커 |
| `src/Mikguk.Cli` | 로컬 콘솔 인터페이스 (`Spectre.Console`) | 동일 `Mikguk.Core` 공유 |
| `tests/Mikguk.Tests` | xUnit 단위·패리티·회귀 테스트 | 33개 (자체 시드 DB 기반으로 독립 실행) |

## 2. 3계층 SQLite 장기기억

- `memory/miku_self.db`: 전역 각인 별명, 봇 본인 취향
- `memory/global_users/{userId}.db`: 유저별 전역 관계(호감도·신뢰도·PAD 감정·개인 별명)
- `memory/guilds/{guildId}/users/{userId}.db`: 서버별 개인 기억
- `memory/guilds/{guildId}/shared.db`: 서버 공용 공개 기억
- `memory/dm/users/{userId}.db`: DM 개인 기억

### 하이브리드 검색 & 만료 필터
- FTS5 `trigram` + `TensorPrimitives.CosineSimilarity` RRF 융합
- `MemoryRepository.IsStaleTemporaryFact`: 상대 시점 표현(`오늘`, `내일`, `모레`, `어제`, `이번주`, `방금`, `아까`, `지금`, `오늘 메뉴`, `곧`)은 2일 이상, 일시 상태(`여행 중`, `출장 중`, `외출 중`, `이동 중`, `식사 중`, `수업 중`, `휴가 중`, `시험 기간`, `감기`, `아파요`, `피곤해요`)는 3일 이상 경과하면 전 카테고리 공통으로 주입에서 제외

## 3. 대화 맥락 · 보안 · 요약기

- **KV-캐시 최적화**: `system` 메시지는 고정 프롬프트를 유지하고, 동적 공간·화자·기억·검색 블록은 마지막 `user` 메시지에 결합합니다.
- **채널 공용 맥락 (`ChannelContextBuffer.BuildMessages`)**: 같은 채널 내 모든 멤버의 최근 발화와 봇 응답을 공유 히스토리로 전달하고, `_transcripts[scopedKey]`는 개인별 백그라운드 요약 워커 전용으로 분리합니다.
- **화자 앵커 & 출력 교정**: 비마스터 응답에 `"마스터"`가 유출되면 `KoreanLocalizer.LocalizeMasterText`로 자동 치환합니다.
- **요약기 오염 방지 (`SessionSummarizer`)**: 비마스터 요약 시 `"마스터"` 포함 사실과 타인 사실 저장을 차단(`fact_cross_speaker` 이벤트 기록)하고, `user_preference` 카테고리를 지원합니다.

## 4. `llama.cpp` 라우터 제어 (`LlamaRouterController`)

- `LoadModelWithEmbedAsync`: 다른 채팅 모델 언로드 → 대상 채팅 모델 적재 → `EMBEDDING_MODEL` 미적재 시 동기 동시 적재
- `UnloadChatModelsAsync(includeEmbed: true)`: 채팅 모델과 임베딩 모델 동시 언로드
- `SwitchModelAsync`: 적재 폴링(`WaitUntilLoadedAsync`), 실패 시 직전 채팅 모델 자동 롤백, `active_model.json` 저장
- 모델 변경 직후 `IEmbedderClient.ResetDiscovery()` 호출로 30초 백오프 없이 즉시 재탐색

## 5. RLHF / DPO 피드백

- 최근 200턴 감사 레코드(`_turnAudits`)를 메모리에 보관해 `/미쿠피드백` 및 마스터 반응(`👍`/`👎`) 시 `logs/rlhf_feedback.jsonl`(UTF-8 원문)과 SQLite `raw_logs.feedback_flag`에 동기 기록합니다.
