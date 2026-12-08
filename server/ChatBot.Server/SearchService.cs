using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace ChatBot.Server;

public enum Intent { None, Ext, Location, Person, Part, Dept }

/// <summary>
/// 검색 결과. Situation = One / OneNoName / Many / Partial / None
/// </summary>
public sealed record SearchResult(Intent Intent, string Situation, string Target, int TotalCount, List<PhoneEntry> Items);

/// <summary>
/// 규칙 기반 검색 (LLM 없음).
/// 순서: 내선 역조회 → 부서 → 위치(층/구역/자리) → 파트/업무 키워드 → 이름.
/// 각 단계는 현재 후보 안에서만 찾고, 걸러서 0건이 되면 그 조건은 건너뛰고 Partial 로 표시한다.
/// </summary>
public sealed class SearchService
{
    // 3~5자리 숫자 = 내선번호 (뒤에 "층" 이 붙으면 제외)
    private static readonly Regex ExtRegex = new(@"(?<!\d)(\d{3,5})(?!\d|\s*층)", RegexOptions.Compiled);
    // "3층", "지하 1층"
    private static readonly Regex FloorRegex = new(@"(지하\s*)?(\d{1,2})\s*층", RegexOptions.Compiled);

    private readonly DirectoryStore _store;
    private readonly ChatBotOptions _opt;

    public SearchService(DirectoryStore store, IOptions<ChatBotOptions> opt)
    {
        _store = store;
        _opt = opt.Value;
    }

    public SearchResult Search(string message)
    {
        var entries = _store.Entries;

        // 1) 내선번호 역조회: "1234 누구야"
        var extMatch = ExtRegex.Match(message);
        if (extMatch.Success)
        {
            var ext = extMatch.Groups[1].Value;
            return Finish(Intent.Ext, ext, entries.Where(e => e.ExtKey == ext).ToList(), false);
        }

        var rest = Text.Norm(message);
        IReadOnlyList<IndexedEntry> cur = entries;
        bool filtered = false, partial = false;

        // 2) 부서 (가장 길게 일치하는 부서명/별칭)
        var dept = FindLongest(cur.SelectMany(e => e.DeptKeys), rest);
        if (dept != null)
        {
            cur = Narrow(cur, e => e.DeptKeys.Contains(dept), true, ref filtered, ref partial);
            rest = RemoveOnce(rest, dept.Value);
        }

        // 3) 위치: 위치값이 있는 행만 대상
        var floorMatch = FloorRegex.Match(message);
        var floorKey = floorMatch.Success ? (floorMatch.Groups[1].Success ? "b" : "") + floorMatch.Groups[2].Value : "";
        var floorLabel = floorMatch.Success ? (floorMatch.Groups[1].Success ? "지하" : "") + floorMatch.Groups[2].Value + "층" : "";
        var located = cur.Where(e => e.HasLocation).ToList();
        var area = FindLongest(located.Where(e => e.AreaKey != null).Select(e => e.AreaKey!), rest);
        var seat = FindLongest(located.SelectMany(e => e.SeatKeys), rest);
        var isLocation = floorKey != "" || area != null || seat != null;
        if (isLocation)
        {
            // HasLocation 만으로는 "찾았다"고 보지 않는다 (위치 전체 목록이 나가는 것 방지)
            cur = Narrow(cur, e => e.HasLocation, false, ref filtered, ref partial);
            if (floorKey != "") cur = Narrow(cur, e => e.FloorKey == floorKey, true, ref filtered, ref partial);
            if (area != null)
            {
                cur = Narrow(cur, e => e.AreaKey == area, true, ref filtered, ref partial);
                rest = RemoveOnce(rest, area.Value);
            }
            if (seat != null)
            {
                cur = Narrow(cur, e => e.SeatKeys.Contains(seat), true, ref filtered, ref partial);
                rest = RemoveOnce(rest, seat.Value);
            }
        }

        // 4) 파트 / 업무 키워드
        var part = FindLongest(cur.SelectMany(e => e.PartKeys), rest);
        if (part != null)
        {
            cur = Narrow(cur, e => e.PartKeys.Contains(part), true, ref filtered, ref partial);
            rest = RemoveOnce(rest, part.Value);
        }

        // 5) 이름
        var person = FindLongest(cur.Where(e => e.NameKey != null).Select(e => e.NameKey!), rest);
        if (person != null)
            cur = Narrow(cur, e => e.NameKey == person, true, ref filtered, ref partial);

        var intent = isLocation ? Intent.Location
                   : person != null ? Intent.Person
                   : part != null ? Intent.Part
                   : dept != null ? Intent.Dept
                   : Intent.None;

        var target = intent switch
        {
            Intent.Location => string.Join(" ", new[] { floorLabel, area?.Display ?? "", seat?.Display ?? "" }.Where(s => s != "")) + " 자리",
            Intent.Person => person!.Display,
            Intent.Part => dept != null ? $"{dept.Display} {part!.Display}" : part!.Display,
            Intent.Dept => dept!.Display,
            _ => "",
        };

        if (!filtered) return Finish(intent, target, new List<IndexedEntry>(), partial);

        // 부서명만 물었으면 대표번호 행만
        if (intent == Intent.Dept)
        {
            var reps = cur.Where(e => e.Src.IsRepresentative).ToList();
            if (reps.Count > 0) cur = reps;
        }

        return Finish(intent, target, cur, partial);
    }

    private SearchResult Finish(Intent intent, string target, IReadOnlyList<IndexedEntry> hits, bool partial)
    {
        // 같은 번호 + 같은 사람은 한 줄로
        var items = hits.Select(e => e.Src)
            .GroupBy(e => (e.Ext, e.PersonName))
            .Select(g => g.First())
            .ToList();

        var situation = items.Count == 0 ? "None"
                      : partial ? "Partial"
                      : items.Count == 1 ? (string.IsNullOrWhiteSpace(items[0].PersonName) ? "OneNoName" : "One")
                      : "Many";

        return new SearchResult(intent, situation, target, items.Count, items.Take(_opt.MaxItems).ToList());
    }

    /// <summary>필터 결과가 0건이면 조건을 건너뛰고 partial 표시. meaningful=false 면 "찾았다"로 치지 않음</summary>
    private static IReadOnlyList<IndexedEntry> Narrow(IReadOnlyList<IndexedEntry> cur, Func<IndexedEntry, bool> pred,
        bool meaningful, ref bool filtered, ref bool partial)
    {
        var next = cur.Where(pred).ToList();
        if (next.Count == 0)
        {
            partial = true;
            return cur;
        }
        if (meaningful) filtered = true;
        return next;
    }

    private static Key? FindLongest(IEnumerable<Key> keys, string text) =>
        keys.Where(k => k.Value.Length > 0 && text.Contains(k.Value, StringComparison.Ordinal))
            .MaxBy(k => k.Value.Length);

    private static string RemoveOnce(string s, string key)
    {
        var idx = s.IndexOf(key, StringComparison.Ordinal);
        return idx < 0 ? s : s.Remove(idx, key.Length);
    }
}
