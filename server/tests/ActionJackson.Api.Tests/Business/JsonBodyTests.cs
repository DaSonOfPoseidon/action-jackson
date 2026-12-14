using ActionJackson.Api.Business;
using ActionJackson.Core.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Api.Tests.Business;

// JsonBody is the API's mapping of Core's JsonBodyReader. These pin that Core reads a content type the way ASP.NET's own
// HasJsonContentType does (the rule the API had before the reading moved to Core, which the edge now shares), and that the refusals
// are the same problem documents as before.
public class JsonBodyTests
{
    public static TheoryData<string?> ContentTypes() =>
    [
        null,
        "",
        "application/json",
        "APPLICATION/JSON",
        "application/json; charset=utf-8",
        "application/json;charset=utf-8;x=y",
        "application/ld+json",
        "application/vnd.api+json",
        "application/vnd.api+JSON; charset=utf-8",
        "application/+json",
        "application/json+x",
        "application/jsonx",
        "application/x-json",
        "text/json",
        "text/plain",
        "text/plain;charset=UTF-8",
        "TEXT/PLAIN",
        "text/plainx",
        "application/",
        "/json",
        "json",
        "application/json, text/plain",
        "multipart/form-data; boundary=abc",
        "application/x-www-form-urlencoded",
    ];

    [Theory]
    [MemberData(nameof(ContentTypes))]
    public void Core_reads_a_content_type_like_aspnet_does(string? contentType)
    {
        var request = new DefaultHttpContext { Request = { ContentType = contentType } }.Request;
        var aspnetPlain = Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var type)
            && type.MediaType.Equals("text/plain", StringComparison.OrdinalIgnoreCase);

        Assert.Equal(request.HasJsonContentType(), JsonBodyReader.IsJson(contentType));
        Assert.Equal(aspnetPlain, JsonBodyReader.IsPlainText(contentType));
    }

    private static async Task<(int Status, string? ContentType, string Body)> Run(IResult result)
    {
        var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Response.Body = new MemoryStream();
        await result.ExecuteAsync(http);
        http.Response.Body.Position = 0;
        return (http.Response.StatusCode, http.Response.ContentType, await new StreamReader(http.Response.Body).ReadToEndAsync());
    }

    private static DefaultHttpContext Post(string contentType, string body, long? length = null)
    {
        var http = new DefaultHttpContext();
        http.Request.ContentType = contentType;
        http.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
        http.Request.ContentLength = length ?? System.Text.Encoding.UTF8.GetByteCount(body);
        return http;
    }

    [Fact]
    public async Task A_wrong_content_type_is_the_415_problem_with_its_sentence()
    {
        var (_, failure) = await JsonBody.ReadAsync<Dictionary<string, object>>(Post("text/plain", "{}").Request, CancellationToken.None);

        var (status, type, body) = await Run(failure!);

        Assert.Equal(415, status);
        Assert.Equal("application/problem+json", type);
        Assert.Contains("\"title\":\"Unsupported Media Type\"", body, StringComparison.Ordinal);
        Assert.Contains("\"detail\":\"Send the request as application/json.\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_over_the_limit_is_the_413_problem()
    {
        var (_, failure) = await JsonBody.ReadAsync<Dictionary<string, object>>(
            Post("application/json", "{}", JsonBody.MaxBytes + 1).Request,
            CancellationToken.None);

        var (status, _, body) = await Run(failure!);

        Assert.Equal(413, status);
        Assert.Contains("\"detail\":\"The request body is larger than 32 KB.\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_body_is_a_400_validation_problem_keyed_by_its_path()
    {
        var (_, failure) = await JsonBody.ReadAsync<Dictionary<string, object>>(Post("application/json", "{").Request, CancellationToken.None);

        var (status, _, body) = await Run(failure!);

        Assert.Equal(400, status);
        Assert.Contains("\"errors\":{\"body\":[\"The request body is not valid JSON.\"]}", body, StringComparison.Ordinal);
    }

    [Fact]
    public void No_refusal_is_an_exception_and_a_good_body_is_not_a_failure()
    {
        Assert.Null(JsonBody.Result(null));
        Assert.IsAssignableFrom<IResult>(JsonBody.Result(new BodyProblem(413, "x")));
    }
}
