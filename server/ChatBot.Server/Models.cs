namespace ChatBot.Server;

/// <summary>
/// 설정값 (appsettings.json 의 "ChatBot" 섹션)
/// </summary>
public sealed class ChatBotOptions
{
    /// <summary>클라이언트가 X-Api-Key 헤더로 보내야 하는 키. 비우면 검사하지 않음</summary>
    public string ApiKey { get; set; } = "";
    /// <summary>1단계: 전화번호부 JSON 파일 경로 (Caché 연동 전 임시)</summary>
    public string DirectoryJsonPath { get; set; } = "data/directory.sample.json";
    /// <summary>답변 템플릿 JSON 파일 경로 (수정하면 재시작 없이 반영)</summary>
    public string TemplatePath { get; set; } = "data/answer-templates.json";
    /// <summary>전화번호부 다시 읽는 주기(분)</summary>
    public int ReloadMinutes { get; set; } = 60;
    /// <summary>같은 사용자의 연속 질문 최소 간격(ms)</summary>
    public int MinIntervalMs { get; set; } = 1000;
    /// <summary>질문 최대 글자 수 (넘으면 자름)</summary>
    public int MaxMessageLength { get; set; } = 200;
    /// <summary>결과 목록 최대 건수</summary>
    public int MaxItems { get; set; } = 20;
    /// <summary>감사 로그 폴더</summary>
    public string AuditLogDir { get; set; } = "logs";

    /// <summary>상대 경로면 실행 폴더 기준으로 바꾼다 (Windows 서비스는 작업 폴더가 system32 라서)</summary>
    public static string Resolve(string path) => Path.Combine(AppContext.BaseDirectory, path);
}

/// <summary>
/// 전화번호부 한 줄. 사람 / 파트(업무) / 자리(위치) 정보 중 있는 것만 채운다.
/// 휴대폰 번호 필드는 일부러 두지 않는다 (원본에 있어도 읽히지 않음).
/// </summary>
public sealed class PhoneEntry
{
    public string Ext { get; set; } = "";
    public string DeptCode { get; set; } = "";
    public string DeptName { get; set; } = "";
    public List<string>? DeptAliases { get; set; }
    public string PartName { get; set; } = "";
    public List<string>? Keywords { get; set; }
    public string PersonName { get; set; } = "";
    public string Position { get; set; } = "";
    /// <summary>부서 대표번호 여부 (부서명만 물었을 때 이 행만 보여줌)</summary>
    public bool IsRepresentative { get; set; }
    /// <summary>위치: null 이 아닌 값만 들어온다. 없으면 빈값</summary>
    public string Floor { get; set; } = "";
    public string Area { get; set; } = "";
    public string Seat { get; set; } = "";
    public List<string>? SeatAliases { get; set; }
}

public sealed record ChatRequest(string? UserId, string? Message, string? SessionId);

public sealed record ChatItem(string Name, string Dept, string Part, string Position, string Ext, string Location);

public sealed record ChatResponse(string Answer, string Intent, string Situation, int TotalCount, List<ChatItem> Items, long ElapsedMs);
