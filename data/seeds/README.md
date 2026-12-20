# 학습 시드 예시 (`data/seeds/`)

실제 개인 대화 데이터가 아닌, **엔진 입출력 규격을 보여주는 합성 예시(seed)** 입니다.  
자체 모델을 파인튜닝하거나 프롬프트를 튜닝할 때 포맷 참고용으로 사용하세요.

| 파일 | 건수 | 설명 |
| :--- | :---: | :--- |
| `sft_examples.jsonl` | 6 | 감정 태그 11종, 마스터/비마스터 앵커, 채널 공용 맥락, 별명 티키타카, 기억 자연 활용, 인젝션 거절, 빈 검색 정직 응답 |
| `dpo_examples.jsonl` | 3 | 오호칭(`마스터` 유출) 교정, AI 상투어 제거, 검색 실패 시 환각 억제 |
| `summary_examples.jsonl` | 2 | `SessionSummarizer` JSON 스키마 (일회성 식사 메뉴 `facts` 제외, `user_preference` · `shared_guild_summary` 분리) |

모델 요구사항 및 RLHF 로그 재학습 연동은 [`../../docs/MODELS.md`](../../docs/MODELS.md)를 참고하세요.
