using PrReviewer.Services;

var builder = WebApplication.CreateBuilder(args);

// ─── Razor Pages + Controllers ───────────────────────────────────────────────
builder.Services.AddRazorPages();
builder.Services.AddControllers();

// ─── Session (used to store GitHub OAuth token server-side) ──────────────────
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout         = TimeSpan.FromHours(8);
    options.Cookie.HttpOnly     = true;
    options.Cookie.IsEssential  = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});

// ─── HTTP clients ─────────────────────────────────────────────────────────────
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient();

builder.Services.AddHttpClient<IAzureDevOpsService, AzureDevOpsService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(60);
});

builder.Services.AddHttpClient<IAiReviewService, AiReviewService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(120);
});

// ─── Application services ─────────────────────────────────────────────────────
builder.Services.AddScoped<IAiReviewService, AiReviewService>();
builder.Services.AddScoped<PrReviewOrchestrator>();

// ─── Pipeline ─────────────────────────────────────────────────────────────────
var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseSession();

app.MapRazorPages();
app.MapControllers();

app.Run();

