using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace ChatBot.Server;

/// <summary>
/// 검색용 키 (정규화한 값 + 화면에 보여줄 원래 값)
/// </summary>
public sealed record Key(string Value, string Display);

/// <summary>
/// 공백/문장부호 제거 + 소문자 정규화. 질문과 데이터에 같은 규칙을 쓴다.
/// </summary>
public static class Text
{
    private static readonly Regex Strip = new(@"[\s\p{P}\p{S}]+", RegexOptions.Compiled);

    public static string Norm(string? s) => string.IsNullOrWhiteSpace(s) ? "" : Strip.Replace(s, "").ToLowerInvariant();

    /// <summary>"3층" → "3", "지하1층" / "B1" → "b1"</summary>
    public static string NormFloor(string? s)
    {
        var n = Norm(s).Replace("층", "");
        if (n.StartsWith("지하")) n = "b" + n.Substring(2);
        return n;
    }

    public static string Digits(string? s) => s == null ? "" : new string(s.Where(char.IsDigit).ToArray());
}

/// <summary>
/// 전화번호부 한 줄 + 미리 정규화해 둔 검색 키
/// </summary>
public sealed class IndexedEntry
{
    public required PhoneEntry Src { get; init; }
    public required string ExtKey { get; init; }
    public required Key[] DeptKeys { get; init; }
    public required Key[] PartKeys { get; init; }
    public Key? NameKey { get; init; }
    public string FloorKey { get; init; } = "";
    public Key? AreaKey { get; init; }
    public required Key[] SeatKeys { get; init; }

    public bool HasLocation => FloorKey != "" || AreaKey != null || SeatKeys.Length > 0;

    public static IndexedEntry From(PhoneEntry e)
    {
        var deptKeys = new[] { e.DeptName }.Concat(e.DeptAliases ?? new())
            .Select(s => new Key(Text.Norm(s), e.DeptName.Trim()))
            .Where(k => k.Value != "").Distinct().ToArray();

        // 파트: "원무파트" 와 "원무" 둘 다 키로. 업무 키워드도 같은 파트로 본다
        var partKeys = new List<Key>();
        var part = Text.Norm(e.PartName);
        if (part != "")
        {
            partKeys.Add(new Key(part, e.PartName.Trim()));
            if (part.EndsWith("파트") && part.Length > 2) partKeys.Add(new Key(part[..^2], e.PartName.Trim()));
        }
        foreach (var kw in e.Keywords ?? new())
        {
            var k = Text.Norm(kw);
            if (k != "") partKeys.Add(new Key(k, part != "" ? e.PartName.Trim() : kw.Trim()));
        }

        // 이름은 2글자 이상만 (1글자는 오탐이 너무 많음)
        var name = Text.Norm(e.PersonName);

        var seatKeys = new[] { e.Seat }.Concat(e.SeatAliases ?? new())
            .Select(s => new Key(Text.Norm(s), string.IsNullOrWhiteSpace(e.Seat) ? (s ?? "").Trim() : e.Seat.Trim()))
            .Where(k => k.Value != "").Distinct().ToArray();

        var area = Text.Norm(e.Area);

        return new IndexedEntry
        {
            Src = e,
            ExtKey = Text.Digits(e.Ext),
            DeptKeys = deptKeys,
            PartKeys = partKeys.Distinct().ToArray(),
            NameKey = name.Length >= 2 ? new Key(name, e.PersonName.Trim()) : null,
            FloorKey = Text.NormFloor(e.Floor),
            AreaKey = area != "" ? new Key(area, e.Area.Trim()) : null,
            SeatKeys = seatKeys,
        };
    }
}

/// <summary>
/// 전화번호부 원본. 1단계는 JSON 파일, Caché 연동은 테이블 확인 후 구현체를 추가한다.
/// </summary>
public interface IDirectorySource
{
    Task<List<PhoneEntry>> LoadAsync(CancellationToken ct);
}

public sealed class JsonFileDirectorySource : IDirectorySource
{
    private static readonly JsonSerializerOptions JsonOpt = new() { PropertyNameCaseInsensitive = true };
    private readonly string _path;

    public JsonFileDirectorySource(IOptions<ChatBotOptions> opt) => _path = ChatBotOptions.Resolve(opt.Value.DirectoryJsonPath);

    public async Task<List<PhoneEntry>> LoadAsync(CancellationToken ct)
    {
        await using var fs = File.OpenRead(_path);
        return await JsonSerializer.DeserializeAsync<List<PhoneEntry>>(fs, JsonOpt, ct) ?? new();
    }
}

/// <summary>
/// 전화번호부를 메모리에 올려두고 주기적으로 다시 읽는다.
/// 읽기 실패 시 직전 데이터를 그대로 쓴다.
/// </summary>
public sealed class DirectoryStore : BackgroundService
{
    private readonly IDirectorySource _source;
    private readonly ChatBotOptions _opt;
    private readonly ILogger<DirectoryStore> _log;
    private volatile IReadOnlyList<IndexedEntry> _entries = Array.Empty<IndexedEntry>();

    public DirectoryStore(IDirectorySource source, IOptions<ChatBotOptions> opt, ILogger<DirectoryStore> log)
    {
        _source = source;
        _opt = opt.Value;
        _log = log;
    }

    public IReadOnlyList<IndexedEntry> Entries => _entries;
    public DateTime? LoadedAt { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var raw = await _source.LoadAsync(ct);
                _entries = raw.Select(IndexedEntry.From).ToList();
                LoadedAt = DateTime.Now;
                _log.LogInformation("전화번호부 로드 {Count}건", _entries.Count);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _log.LogError(ex, "전화번호부 로드 실패 - 직전 데이터 유지 ({Count}건)", _entries.Count);
            }

            try { await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, _opt.ReloadMinutes)), ct); }
            catch (OperationCanceledException) { break; }
        }
    }
}
