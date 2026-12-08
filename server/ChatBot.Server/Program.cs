using System.Diagnostics;
using ChatBot.Server;
using Microsoft.Extensions.Options;

// Windows 서비스로 돌 때 작업 폴더가 system32 이므로 실행 폴더를 기준으로 잡는다
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Services.AddWindowsService(o => o.ServiceName = "InhaChatBot");
builder.Services.Configure<ChatBotOptions>(builder.Configuration.GetSection("ChatBot"));

// shortcut: 1단계는 JSON 파일 원본, Caché 테이블 확인 후 CacheDirectorySource 로 교체
builder.Services.AddSingleton<IDirectorySource, JsonFileDirectorySource>();
builder.Services.AddSingleton<DirectoryStore>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DirectoryStore>());
builder.Services.AddSingleton<SearchService>();
builder.Services.AddSingleton<AnswerTemplates>();
builder.Services.AddSingleton<AuditLog>();
builder.Services.AddSingleton<ChatService>();

var app = builder.Build();
var opt = app.Services.GetRequiredService<IOptions<ChatBotOptions>>().Value;

// 같은 서버의 다른 프로그램 보호: 게이트웨이 프로세스 우선순위를 낮춘다
try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; }
catch (Exception ex) { app.Logger.LogWarning(ex, "프로세스 우선순위 변경 실패"); }

// API 키 검사 (/api/chat 만)
app.Use(async (ctx, next) =>
{
    if (!string.IsNullOrEmpty(opt.ApiKey)
        && ctx.Request.Path.StartsWithSegments("/api/chat")
        && ctx.Request.Headers["X-Api-Key"] != opt.ApiKey)
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next();
});

app.MapPost("/api/chat", (ChatRequest req, HttpContext ctx, ChatService chat) =>
    Results.Ok(chat.Handle(req, ctx.Connection.RemoteIpAddress?.ToString() ?? "")));

app.MapGet("/api/health", (DirectoryStore store) =>
    Results.Ok(new { status = "ok", entries = store.Entries.Count, loadedAt = store.LoadedAt }));

app.Run();
