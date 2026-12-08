# ChatBot
사내 챗봇 서비스 — 내부망 전화번호 / 담당자 조회

## 구조

```
EMR (.NET Framework 4.8.1, WinForms)  ──HTTP JSON──▶  챗봇 게이트웨이 (.NET 8, Windows 서비스)
  client/ChatBotApiClient.cs                            server/ChatBot.Server
                                                          ├ 규칙 검색 (부서 → 위치 → 파트 → 이름, 내선 역조회)
                                                          ├ 답변 템플릿 (data/answer-templates.json)
                                                          └ 감사 로그 (logs/audit-yyyyMMdd.log)
                                                      전화번호부: 1단계 JSON 파일 → Caché 연동 예정
```

- 1단계는 LLM 없이 동작 (2단계에서 llama-server 로 슬롯 추출 + 답변 생성 추가, 바쁘면 템플릿으로 폴백)
- 번호·이름은 항상 데이터에서 나온다. 휴대폰 번호는 필드 자체가 없다.
- 게이트웨이 프로세스는 BelowNormal 우선순위로 돈다.

## 실행 (개발 PC)

```
cd server/ChatBot.Server
dotnet run
```

테스트 (PowerShell):

```
Invoke-RestMethod -Method Post -Uri http://localhost:5080/api/chat -Headers @{ "X-Api-Key" = "CHANGE-ME" } -ContentType "application/json; charset=utf-8" -Body ([Text.Encoding]::UTF8.GetBytes('{"userId":"test","message":"it운영팀 원무파트 담당자 누구야?"}'))
```

## 배포 (Windows Server, 런타임 설치 불필요)

```
dotnet publish server/ChatBot.Server -c Release -r win-x64 --self-contained true -o publish
```

`publish` 폴더를 서버(예: `D:\ChatBot`)에 복사한 뒤 관리자 명령 프롬프트에서:

```
sc.exe create InhaChatBot binPath= "D:\ChatBot\ChatBot.Server.exe" start= auto
sc.exe start InhaChatBot
netsh advfirewall firewall add rule name="InhaChatBot" dir=in action=allow protocol=TCP localport=5080
```

- `appsettings.json` 의 `ChatBot:ApiKey` 를 바꾸고, EMR 쪽 `ChatBotApiClient.ApiKey` 에 같은 값을 넣는다.
- 답변 문구는 `data/answer-templates.json` 을 고치면 재시작 없이 반영된다. 키는 `{의도}.{상황}` → 없으면 `{상황}`.
  - 의도: Ext / Location / Person / Part / Dept / None
  - 상황: One / OneNoName / Many / Partial / None / Empty / RateLimited
  - 변수: {TARGET} {NAME} {EXT} {DEPT} {PART} {COUNT}
- 전화번호부는 `ReloadMinutes` 마다 다시 읽고, 실패하면 직전 데이터를 유지한다.
