# 배포 및 셀프호스팅 가이드

## 1. 권장 구성

- **봇 호스트 (`<BOT_HOST>`)**: Linux x64, .NET 11 런타임, Docker (SearXNG용)
- **LLM 호스트 (`<LLM_HOST>`)**: `llama-server` 라우터 모드 (`:1234`, 채팅 모델 + 임베딩 모델) 또는 OpenAI 호환 엔드포인트

## 2. Linux x64 게시 및 실행

```bash
dotnet test Mikguk.sln -c Release --nologo
dotnet publish src/Mikguk.Discord/Mikguk.Discord.csproj -c Release -r linux-x64 --no-self-contained -o publish/discord --nologo
dotnet publish src/Mikguk.Cli/Mikguk.Cli.csproj -c Release -r linux-x64 --no-self-contained -o publish/cli --nologo
```

실운영 디렉터리 예시:
- `/opt/mikguk/dotnet/discord/` — 게시된 `Mikguk.Discord` 바이너리
- `/opt/mikguk/runtime/` — `.env`, `config/`, `memory/`, `logs/`

systemd 유닛 예시 (`/etc/systemd/system/mikguk-discord-bot.service`):

```ini
[Unit]
Description=Mikguk Discord Bot (.NET 11)
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
WorkingDirectory=/opt/mikguk/runtime
Environment=MIKGUK_ROOT=/opt/mikguk/runtime
ExecStart=/opt/mikguk/dotnet/discord/Mikguk.Discord --root /opt/mikguk/runtime
Restart=on-failure
RestartSec=5

[Install]
WantedBy=multi-user.target
```

## 3. SearXNG 검색 엔진 실행

```bash
cd deploy/searxng
docker compose up -d
```

`.env`에 아래 항목을 설정합니다:

```ini
SEARCH_PROVIDER=searxng
SEARXNG_BASE_URL=http://127.0.0.1:8888
```

## 4. `llama.cpp` 라우터 설정 예시

`config/alma_models_pulse.ini.example`을 참고해 채팅 모델과 임베딩 모델을 등록한 뒤 `.env`의 `DISCORD_LLM_BASE_URL`, `EMBEDDING_BASE_URL`, `DISCORD_LLM_MODEL`, `EMBEDDING_MODEL`을 맞춥니다.
