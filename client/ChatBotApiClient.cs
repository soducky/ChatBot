using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;

// TODO: 채팅 화면을 넣을 EMR 프로젝트의 namespace 로 변경 (확인 필요)
namespace INHIS.ChatBot.Win
{
    /// <summary>
    /// 챗봇 서버 요청
    /// </summary>
    [DataContract]
    public class ChatBotRequest
    {
        [DataMember(Name = "userId")] public string UserId { get; set; }
        [DataMember(Name = "message")] public string Message { get; set; }
        [DataMember(Name = "sessionId")] public string SessionId { get; set; }
    }

    /// <summary>
    /// 결과 목록 한 줄 (UltraGrid 바인딩용)
    /// </summary>
    [DataContract]
    public class ChatBotItem
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "dept")] public string Dept { get; set; }
        [DataMember(Name = "part")] public string Part { get; set; }
        [DataMember(Name = "position")] public string Position { get; set; }
        [DataMember(Name = "ext")] public string Ext { get; set; }
        [DataMember(Name = "location")] public string Location { get; set; }
    }

    /// <summary>
    /// 챗봇 서버 응답
    /// </summary>
    [DataContract]
    public class ChatBotResponse
    {
        /// <summary>화면에 보여줄 답변 문장</summary>
        [DataMember(Name = "answer")] public string Answer { get; set; }
        /// <summary>Ext / Location / Person / Part / Dept / None</summary>
        [DataMember(Name = "intent")] public string Intent { get; set; }
        /// <summary>One / OneNoName / Many / Partial / None / Empty / RateLimited</summary>
        [DataMember(Name = "situation")] public string Situation { get; set; }
        [DataMember(Name = "totalCount")] public int TotalCount { get; set; }
        [DataMember(Name = "items")] public List<ChatBotItem> Items { get; set; }
        [DataMember(Name = "elapsedMs")] public long ElapsedMs { get; set; }
    }

    /// <summary>
    /// 챗봇 서버 통신. HttpClient 는 화면마다 만들지 않고 하나만 쓴다 (소켓 고갈 방지).
    /// 외부 라이브러리 없이 DataContractJsonSerializer 사용 (System.Runtime.Serialization 참조 필요).
    /// </summary>
    public static class ChatBotApiClient
    {
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        /// <summary>서버 주소 (예: http://10.0.0.10:5080) — TODO: 설정 위치 확인 필요</summary>
        public static string BaseUrl { get; set; } = "";

        /// <summary>서버 appsettings.json 의 ChatBot:ApiKey 와 같은 값</summary>
        public static string ApiKey { get; set; } = "";

        /// <summary>
        /// 질문을 보내고 답변을 받는다. 통신 실패 시 예외를 그대로 던지므로 화면에서 잡아서 안내한다.
        /// </summary>
        public static async Task<ChatBotResponse> AskAsync(string userId, string message)
        {
            if (string.IsNullOrEmpty(BaseUrl)) throw new InvalidOperationException("챗봇 서버 주소가 설정되지 않았습니다.");

            var body = Serialize(new ChatBotRequest { UserId = userId, Message = message, SessionId = "" });

            using (var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl.TrimEnd('/') + "/api/chat"))
            {
                req.Headers.Add("X-Api-Key", ApiKey);
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using (var res = await _http.SendAsync(req).ConfigureAwait(false))
                {
                    res.EnsureSuccessStatusCode();
                    var bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    var result = Deserialize<ChatBotResponse>(bytes);
                    if (result.Items == null) result.Items = new List<ChatBotItem>();
                    return result;
                }
            }
        }

        private static string Serialize<T>(T obj)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(ms, obj);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static T Deserialize<T>(byte[] bytes)
        {
            using (var ms = new MemoryStream(bytes))
            {
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(ms);
            }
        }
    }
}
