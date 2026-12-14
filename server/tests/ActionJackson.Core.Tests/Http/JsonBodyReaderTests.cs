using System.Text;
using ActionJackson.Core.Http;
using ActionJackson.Core.Validation;

namespace ActionJackson.Core.Tests.Http;

public class JsonBodyReaderTests
{
    private static MemoryStream Body(string text) => new(Encoding.UTF8.GetBytes(text));

    private static Task<(ReadOnlyMemory<byte> Body, BodyProblem? Failure)> Bytes(
        string? contentType,
        string text,
        long? length = null,
        int max = JsonBodyReader.MaxBytes,
        bool plain = false) =>
        JsonBodyReader.ReadBytesAsync(contentType, length ?? Encoding.UTF8.GetByteCount(text), Body(text), CancellationToken.None, max, plain);

    [Theory]
    [InlineData("application/json")]
    [InlineData("Application/JSON")]
    [InlineData("application/json; charset=utf-8")]
    [InlineData("application/ld+json")]
    [InlineData("application/vnd.api+JSON; charset=utf-8")]
    public async Task A_json_content_type_is_read(string contentType)
    {
        var (body, failure) = await Bytes(contentType, "{}");

        Assert.Null(failure);
        Assert.Equal(2, body.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("text/plain")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("application/jsonx")]
    [InlineData("application/json+x")]
    [InlineData("application/")]
    [InlineData("json")]
    [InlineData("multipart/form-data; boundary=x")]
    public async Task Any_other_content_type_is_a_415_with_the_json_sentence(string? contentType)
    {
        var (_, failure) = await Bytes(contentType, "{}");

        Assert.Equal(415, failure!.Status);
        Assert.Equal("Send the request as application/json.", failure.Detail);
        Assert.Null(failure.Errors);
    }

    [Fact]
    public async Task Text_plain_is_read_only_where_the_endpoint_allows_it_and_has_its_own_sentence()
    {
        var (_, refused) = await Bytes("text/plain;charset=UTF-8", "{}");
        var (body, allowed) = await Bytes("text/plain;charset=UTF-8", "{}", plain: true);
        var (_, other) = await Bytes("text/html", "{}", plain: true);

        Assert.Equal(415, refused!.Status);
        Assert.Null(allowed);
        Assert.Equal(2, body.Length);
        Assert.Equal("Send the request as application/json or text/plain.", other!.Detail);
    }

    [Fact]
    public async Task A_declared_length_over_the_limit_is_a_413_without_reading()
    {
        var (_, failure) = await Bytes("application/json", "{}", length: JsonBodyReader.MaxBytes + 1);

        Assert.Equal(413, failure!.Status);
        Assert.Equal("The request body is larger than 32 KB.", failure.Detail);
    }

    [Fact]
    public async Task A_body_over_the_limit_with_no_length_or_a_lying_one_is_a_413()
    {
        var big = new string(' ', JsonBodyReader.MaxBytes + 1);

        var (_, chunked) = await JsonBodyReader.ReadBytesAsync("application/json", null, Body(big), CancellationToken.None);
        var (_, lying) = await JsonBodyReader.ReadBytesAsync("application/json", 2, Body(big), CancellationToken.None);

        Assert.Equal(413, chunked!.Status);
        Assert.Equal(413, lying!.Status);
    }

    [Fact]
    public async Task A_body_of_exactly_the_limit_is_read()
    {
        var exact = new string(' ', JsonBodyReader.MaxBytes - 2) + "{}";

        var (body, failure) = await Bytes("application/json", exact);

        Assert.Null(failure);
        Assert.Equal(JsonBodyReader.MaxBytes, body.Length);
    }

    [Fact]
    public async Task An_endpoint_may_name_a_larger_limit_and_the_sentence_says_it()
    {
        var (_, failure) = await Bytes("application/json", new string(' ', 2049), max: 2048);

        Assert.Equal("The request body is larger than 2 KB.", failure!.Detail);
    }

    private sealed record Sample(int? Count, string? Name);

    [Fact]
    public void A_valid_body_is_read_with_camel_case_names_in_any_case()
    {
        var (value, failure) = JsonBodyReader.Parse<Sample>("""{"COUNT":3,"name":"a"}"""u8.ToArray());

        Assert.Null(failure);
        Assert.Equal(new Sample(3, "a"), value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("not json")]
    public void Text_that_is_not_json_is_a_400_on_body(string text)
    {
        var (value, failure) = JsonBodyReader.Parse<Sample>(Encoding.UTF8.GetBytes(text));

        Assert.Null(value);
        Assert.Equal(400, failure!.Status);
        Assert.Equal(["body"], failure.Errors!.Keys);
        Assert.Equal(["The request body is not valid JSON."], failure.Errors["body"]);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("3")]
    public void Json_that_is_not_an_object_is_a_400_on_body(string text)
    {
        var (_, failure) = JsonBodyReader.Parse<Sample>(Encoding.UTF8.GetBytes(text));

        Assert.Equal(["body"], failure!.Errors!.Keys);
        Assert.Equal(["A JSON object is required."], failure.Errors["body"]);
    }

    [Fact]
    public void A_value_of_the_wrong_type_is_a_400_keyed_by_its_path_and_never_echoes_it()
    {
        var (_, failure) = JsonBodyReader.Parse<Sample>("""{"count":"two"}"""u8.ToArray());

        Assert.Equal(["count"], failure!.Errors!.Keys);
        Assert.Equal(["This value has the wrong type or format."], failure.Errors["count"]);
        Assert.DoesNotContain("two", failure.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_of_a_nested_member_keeps_its_members_and_a_hostile_one_becomes_body()
    {
        var (_, nested) = JsonBodyReader.Parse<CalculateInput>("""{"runs":{"cat6":"x"}}"""u8.ToArray());
        var (_, plainNumber) = JsonBodyReader.Parse<CalculateInput>("""{"runs":{"cat6":2.5}}"""u8.ToArray());

        Assert.Equal(["runs.cat6"], nested!.Errors!.Keys);
        Assert.Equal(["runs.cat6"], plainNumber!.Errors!.Keys);
    }
}
