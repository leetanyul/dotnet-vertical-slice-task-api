using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

#if !TEST_SUITE
var token = await DemoLogin.TokenAsync(args.FirstOrDefault() ?? "alice");
Console.Write(token);
#endif

// 로컬 realm의 로그인 폼만 사용한다. 토큰과 쿠키를 파일이나 로그에 남기지 않는다.
internal static class DemoLogin
{
    public static async Task<string> TokenAsync(string user)
    {
        var issuer = $"http://localhost:{Port("KEYCLOAK_PORT", 18183)}/realms/tasks";
        var redirect = $"http://localhost:{Port("API_PORT", 18083)}/swagger/oauth2-redirect.html";
        var verifier = Encode(RandomNumberGenerator.GetBytes(48));
        var challenge = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Guid.NewGuid().ToString("N");
        var endpoint = issuer + "/protocol/openid-connect/";
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        using var page = await client.GetAsync(endpoint + "auth?client_id=task-swagger&scope=openid&response_type=code" +
            $"&redirect_uri={Uri.EscapeDataString(redirect)}&state={state}&code_challenge={challenge}&code_challenge_method=S256");
        page.EnsureSuccessStatusCode();
        var html = await page.Content.ReadAsStringAsync();
        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
        var action = WebUtility.HtmlDecode(Regex.Match(html, "<form[^>]* action=\"([^\"]+)\"").Groups[1].Value);
        if (!action.StartsWith(issuer + "/login-actions/", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected demo login form.");
        using var login = await client.PostAsync(action, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = user,
            ["password"] = Environment.GetEnvironmentVariable("TASK_DEMO_PASSWORD") ?? "demo-local-only"
        }));
        var location = login.Headers.Location ?? throw new InvalidOperationException("Demo login failed.");
        var query = System.Web.HttpUtility.ParseQueryString(location.Query);
        if (location.GetLeftPart(UriPartial.Path) != redirect || query["state"] != state || query["code"] is not { } code)
            throw new InvalidOperationException("Unexpected redirect.");
        client.DefaultRequestHeaders.Remove("Cookie");
        using var response = await client.PostAsync(endpoint + "token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = "task-swagger",
            ["redirect_uri"] = redirect,
            ["code"] = code,
            ["code_verifier"] = verifier
        }));
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("access_token").GetString()!;
    }

    private static string Encode(byte[] input) => Convert.ToBase64String(input).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static int Port(string key, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(key), out var port) ? port : fallback;
}
