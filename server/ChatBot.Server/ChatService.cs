using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace ChatBot.Server;

/// <summary>
/// 답변 템플릿. "{의도}.{상황}" 키를 먼저 찾고 없으면 "{상황}" 키를 쓴다.
/// 파일을 고치면 다음 질문부터 반영된다 (재시작 불필요).
/// </summary>
public sealed class AnswerTemplates
{
    private const string Fallback = "죄송해요, 지금은 답변을 만들 수 없어요. 잠시 후 다시 물어봐 주세요.";
    private readonly string _path;
    private readonly ILogger<AnswerTemplates> _log;
    private readonly object _lock = new();
    private Dictionary<string, string[]> _map = new();
    private DateTime _loadedWriteTime;

    public AnswerTemplates(IOptions<ChatBotOptions> opt, ILogger<AnswerTemplates> log)
    {
        _path = ChatBotOptions.Resolve(opt.Value.TemplatePath);
        _log = log;
    }

    public string Render(string intent, string situation, IReadOnlyDictionary<string, string> vars)
    {
        var map = GetMap();
        if (!map.TryGetValue($"{intent}.{situation}", out var list) && !map.TryGetValue(situation, out list))
            return Fallback;
        if (list.Length == 0) return Fallback;

        var text = list[Random.Shared.Next(list.Length)];
        foreach (var kv in vars) text = text.Replace("{" + kv.Key + "}", kv.Value);
        return text;
    }

    private Dictionary<string, string[]> GetMap()
    {
        lock (_lock)
        {
            try
            {
                var wt = File.GetLastWriteTimeUtc(_path);
                if (wt != _loadedWriteTime)
                {
                    _map = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(_path)) ?? new();
                    _loadedWriteTime = wt;
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "답변 템플릿 로드 실패 - 직전 템플릿 유지");
            }
            return _map;
        }
    }
}

/// <summary>
/// 감사 로그: 누가 언제 무엇을 조회했는지 일자별 파일로 남긴다.
/// </summary>
public sealed class AuditLog
{
    private readonly string _dir;
    private readonly object _lock = new();

    public AuditLog(IOptions<ChatBotOptions> opt)
    {
        _dir = ChatBotOptions.Resolve(opt.Value.AuditLogDir);
        Directory.CreateDirectory(_dir);
    }

    public void Write(string userId, string ip, string message, string intent, string situation, int count, long ms)
    {
        var now = DateTime.Now;
        var line = string.Join('\t', now.ToString("yyyy-MM-dd HH:mm:ss"), userId, ip, intent, situation, count, ms,
            message.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')) + Environment.NewLine;
        lock (_lock)
        {
            File.AppendAllText(Path.Combine(_dir, $"audit-{now:yyyyMMdd}.log"), line, Encoding.UTF8);
        }
    }
}

/// <summary>
/// 질문 1건 처리: 입력 검증 → 연속 질문 제한 → 검색 → 템플릿 답변 → 감사 로그
/// </summary>
public sealed class ChatService
{
    private readonly SearchService _search;
    private readonly AnswerTemplates _templates;
    private readonly AuditLog _audit;
    private readonly ChatBotOptions _opt;
    private readonly ConcurrentDictionary<string, long> _lastAsk = new();

    public ChatService(SearchService search, AnswerTemplates templates, AuditLog audit, IOptions<ChatBotOptions> opt)
    {
        _search = search;
        _templates = templates;
        _audit = audit;
        _opt = opt.Value;
    }

    public ChatResponse Handle(ChatRequest req, string ip)
    {
        var sw = Stopwatch.StartNew();
        var userId = (req.UserId ?? "").Trim();
        var message = (req.Message ?? "").Trim();
        if (message.Length > _opt.MaxMessageLength) message = message[.._opt.MaxMessageLength];

        if (message.Length == 0)
            return Simple("Empty", sw);

        // 같은 사용자 연타 방지 (사용자 ID 가 없으면 IP 기준)
        var who = userId != "" ? userId : ip;
        var now = Environment.TickCount64;
        var last = _lastAsk.GetValueOrDefault(who, long.MinValue / 2);
        if (now - last < _opt.MinIntervalMs)
            return Simple("RateLimited", sw);
        _lastAsk[who] = now;

        var r = _search.Search(message);
        var first = r.Items.FirstOrDefault();
        var vars = new Dictionary<string, string>
        {
            ["TARGET"] = r.Target,
            ["COUNT"] = r.TotalCount.ToString(),
            ["NAME"] = first?.PersonName.Trim() ?? "",
            ["EXT"] = first?.Ext.Trim() ?? "",
            ["DEPT"] = first?.DeptName.Trim() ?? "",
            ["PART"] = first?.PartName.Trim() ?? "",
        };
        var answer = _templates.Render(r.Intent.ToString(), r.Situation, vars);
        var items = r.Items.Select(e => new ChatItem(e.PersonName, e.DeptName, e.PartName, e.Position, e.Ext, FormatLocation(e))).ToList();

        sw.Stop();
        _audit.Write(userId, ip, message, r.Intent.ToString(), r.Situation, r.TotalCount, sw.ElapsedMilliseconds);
        return new ChatResponse(answer, r.Intent.ToString(), r.Situation, r.TotalCount, items, sw.ElapsedMilliseconds);
    }

    private ChatResponse Simple(string situation, Stopwatch sw) =>
        new(_templates.Render("", situation, new Dictionary<string, string>()), "None", situation, 0, new List<ChatItem>(), sw.ElapsedMilliseconds);

    /// <summary>"3" / "창구" / "오른쪽" → "3층 창구 오른쪽"</summary>
    private static string FormatLocation(PhoneEntry e)
    {
        var floor = e.Floor.Trim();
        if (floor != "" && floor.All(char.IsDigit)) floor += "층";
        return string.Join(" ", new[] { floor, e.Area.Trim(), e.Seat.Trim() }.Where(s => s != ""));
    }
}
