# SearXNG 셀프호스팅 검색 배포 가이드

봇 호스트에서 **무료·무제한 메타검색(`format=json`)**을 띄우는 구성입니다.

> - SearXNG는 **`127.0.0.1:8888`** 로컬 전용 바인딩으로 외부에 노출되지 않습니다.
> - `docker-compose.yml`에는 SELinux 대응용 `:ro,z` 볼륨 라벨이 적용되어 있습니다.

## 1. 비밀 키 교체
```bash
cd deploy/searxng
sed -i "s/CHANGE_ME_TO_A_RANDOM_LONG_SECRET_KEY/$(openssl rand -hex 32)/" settings.yml
```

## 2. 실행
```bash
docker compose up -d
# Podman 사용 시:
# podman compose up -d
```

## 3. JSON API 동작 확인
```bash
curl "http://127.0.0.1:8888/search?q=하츠네+미쿠&format=json&language=ko" | head -c 400
```

## 4. `.env` 연동
```env
DISCORD_LLM_BASE_URL=http://<LLM_HOST>:1234/v1
SEARCH_PROVIDER=searxng
SEARXNG_BASE_URL=http://127.0.0.1:8888
# 선택 폴백 (SearXNG 장애 시 자동 사용)
GOOGLE_CSE_API_KEY=
GOOGLE_CSE_CX=
```

## 5. C# CLI에서 바로 테스트
```bash
dotnet run --project src/Mikguk.Cli -- test-search --query "하츠네 미쿠 콘서트"
```
