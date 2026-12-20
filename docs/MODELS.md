# AI 모델 구성 가이드

이 프로젝트는 **OpenAI 호환 `/v1/chat/completions` 및 `/v1/embeddings` API**를 사용하는 모든 모델과 연동할 수 있습니다.  
기본 설정은 하츠네 미쿠 페르소나에 맞춘 전용 파인튜닝 모델을 기준으로 되어 있지만, **일반 범용 모델로도 바로 구동 가능**합니다.

## 1. 모델 역할 구성

| 역할 | 권장 기본값 | 설명 |
| :--- | :--- | :--- |
| **채팅 모델 (메인)** | `<your-chat-model>` (예: 한국어 지원 12B급 Q4_K_M) | 일상 대화, 다중 화자 맥락 이해, 감정 태그 출력, 백그라운드 요약 |
| **채팅 모델 (경량)** | `<your-light-model>` (예: 4B급 Q4_K_M, 선택) | 저사양/저메모리 환경용 경량 채팅 모델 (`/미쿠모델`로 전환) |
| **임베딩 모델** | `kure-v1` (KURE-v1 Q8_0, 1024차원) | 한국어 장기기억 의미 검색(RRF). 미적재 시 FTS5 `trigram` 검색으로 자동 폴백 |

> 작성자의 전용 파인튜닝 모델은 **비공개**이며 본 저장소에 포함·배포되지 않습니다. 아래 출력 규격을 참고해 OpenAI 호환 범용 모델이나 직접 학습한 모델을 연결해 사용하세요.

## 2. 전용 모델이 맞추는 출력 규격

직접 모델을 파인튜닝하거나 프롬프트를 조정할 때 참고하는 규격입니다:

1. **선행 감정 태그 (선택 사항)**: 응답 맨 앞에 `[기쁨]`, `[장난]`, `[부끄러움]`, `[진지]`, `[놀람]`, `[응원]`, `[위로]`, `[평온]`, `[삐짐]`, `[걱정]`, `[슬픔]` 중 하나를 붙입니다. (`EmotionTagParser`가 파싱해 PAD 감정 상태에 반영하고, 채팅 화면 출력 시 태그를 숨깁니다.)
2. **Thinking OFF (즉각 응답)**: 채팅 요청 시 기본적으로 `reasoning_effort: "none"`을 전달합니다.
3. **화자 구분 및 호칭**: 채널 공용 히스토리는 `[호칭]: 내용` 형태로 전달되며, 비마스터 발화에는 말미 앵커(`[지금 대답할 상대: {호칭} (마스터 아님 — 절대 마스터라고 부르지 마세요)]`)가 추가됩니다.
4. **백그라운드 요약 JSON**: `SessionSummarizer`가 `episodic_summary`, `emotion_tag`, `importance_score`, `facts`, `nicknames`, `mood_appraisal` 스키마의 JSON 1개를 요청합니다.
5. **도구 호출(선택)**: `config/tools_discord.yaml`에서 도구를 활성화하면 OpenAI 호환 `tool_calls` 포맷을 사용합니다.

## 3. 범용 OpenAI 호환 모델로 실행하기

전용 모델이 없어도 **LM Studio**, **llama.cpp**, **vLLM**, **Ollama** 등에서 한국어를 지원하는 모델(예: Gemma, Qwen, Llama 계열)을 띄우고 `.env`만 맞추면 바로 동작합니다.

```env
DISCORD_LLM_BASE_URL=http://localhost:1234/v1
DISCORD_LLM_API_KEY=lm-studio
DISCORD_LLM_MODEL=<사용할-모델-ID>

EMBEDDING_BASE_URL=http://localhost:1234/v1
EMBEDDING_API_KEY=lm-studio
EMBEDDING_MODEL=kure-v1
```

> 범용 모델을 쓸 경우에도 `Mikguk.Discord`의 출력 가드(`LocalizeMasterText`)와 만료 필터, 채널 맥락 공유, 요약 오염 차단 가드는 그대로 동작합니다. 다만 감정 태그 준수율과 페르소나 일관성은 전용 파인튜닝 모델보다 낮을 수 있습니다.

## 4. `llama.cpp` 라우터 모드 (`models.ini`)

메모리가 제한된 환경(예: RAM 14 GB)에서는 채팅 모델 1개 + 임베딩 모델 1개만 동시 적재하는 구성을 권장합니다.

- 예시 파일: [`config/alma_models_pulse.ini.example`](../config/alma_models_pulse.ini.example)
- `/미쿠전원 on` 실행 시 채팅 모델과 `EMBEDDING_MODEL`을 동기적으로 함께 적재합니다.
- `/미쿠전원 off` 실행 시 채팅 모델과 `EMBEDDING_MODEL`을 함께 언로드합니다.
- `/미쿠모델` 전환 시 기존 채팅 모델을 내리고 새 모델을 적재한 뒤, 실패하면 직전 모델로 자동 롤백합니다.

## 5. 임베딩 모델 안내

- **권장**: `KURE-v1` (한국어 특화, 1024차원, Q8_0 약 0.6 GB)
- **경량 대안**: `nomic-embed-text-v1.5` (Q8_0 약 0.14 GB)
- 임베딩 모델이 내려가 있거나 미설정 상태이면 30초 백오프 후 FTS5 `trigram` 키워드 검색으로 자동 폴백합니다.

## 6. 자체 데이터셋 & 파인튜닝 연동

- 합성 학습 시드 예시: [`data/seeds/`](../data/seeds/README.md) (`sft_examples.jsonl`, `dpo_examples.jsonl`, `summary_examples.jsonl`)
- 봇 운영 중 `/미쿠피드백` 명령어와 마스터의 이모지 반응(`👍`/`👎`)을 통해 `logs/rlhf_feedback.jsonl`에 `prompt`, `raw_reply`, `chosen`, `rejected` 필드가 UTF-8 JSONL로 자동 누적됩니다. 이 로그를 SFT/DPO 학습 데이터로 활용해 원하는 캐릭터·모델로 지속 개선할 수 있습니다.
