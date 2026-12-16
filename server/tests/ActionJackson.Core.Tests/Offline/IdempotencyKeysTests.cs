using System.Text;
using ActionJackson.Core.Offline;

namespace ActionJackson.Core.Tests.Offline;

public class IdempotencyKeysTests
{
    private const string Key = "0f8fad5b-d9cb-469f-a165-70867728950e";

    [Fact]
    public void No_header_is_no_key_and_is_valid()
    {
        Assert.Equal(new KeyRead(null, true), IdempotencyKeys.Read([]));
    }

    [Fact]
    public void One_hyphenated_uuid_is_the_key_in_lower_case()
    {
        Assert.Equal(new KeyRead(Key, true), IdempotencyKeys.Read([Key]));
        Assert.Equal(new KeyRead(Key, true), IdempotencyKeys.Read([Key.ToUpperInvariant()]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-uuid")]
    [InlineData("0f8fad5bd9cb469fa16570867728950e")]
    [InlineData("{0f8fad5b-d9cb-469f-a165-70867728950e}")]
    [InlineData("(0f8fad5b-d9cb-469f-a165-70867728950e)")]
    [InlineData(" 0f8fad5b-d9cb-469f-a165-70867728950e")]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e ")]
    public void Anything_else_is_not_valid(string value)
    {
        Assert.Equal(new KeyRead(null, false), IdempotencyKeys.Read([value]));
    }

    [Fact]
    public void Two_values_and_a_null_value_are_not_valid()
    {
        Assert.Equal(new KeyRead(null, false), IdempotencyKeys.Read([Key, Key]));
        Assert.Equal(new KeyRead(null, false), IdempotencyKeys.Read([null]));
    }

    [Fact]
    public void The_hash_is_lower_case_sha256_of_the_endpoint_a_zero_byte_and_the_body()
    {
        var endpoint = IdempotencyKeys.ConsultationEndpoint(Site.Lan);
        var hash = IdempotencyKeys.Hash(endpoint, "{}"u8);

        Assert.Matches("^[0-9a-f]{64}$", hash);
        var expected = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(endpoint + "\0{}")));
        Assert.Equal(expected, hash);
    }

    [Fact]
    public void A_changed_byte_or_endpoint_is_a_different_hash()
    {
        var lan = IdempotencyKeys.ConsultationEndpoint(Site.Lan);

        Assert.NotEqual(IdempotencyKeys.Hash(lan, "{}"u8), IdempotencyKeys.Hash(lan, "{ }"u8));
        Assert.NotEqual(IdempotencyKeys.Hash(lan, "{}"u8), IdempotencyKeys.Hash(IdempotencyKeys.ConsultationEndpoint(Site.Car), "{}"u8));
        Assert.NotEqual(IdempotencyKeys.Hash(lan, "{}"u8), IdempotencyKeys.Hash(IdempotencyKeys.AppointmentEndpoint(Site.Lan), "{}"u8));
    }

    [Fact]
    public void The_endpoints_are_the_ones_the_receipts_store()
    {
        Assert.Equal("POST /api/lan/consultations", IdempotencyKeys.ConsultationEndpoint(Site.Lan));
        Assert.Equal("POST /api/car/consultations", IdempotencyKeys.ConsultationEndpoint(Site.Car));
        Assert.Equal("POST /api/lan/appointments", IdempotencyKeys.AppointmentEndpoint(Site.Lan));
        Assert.Equal("POST /api/car/appointments", IdempotencyKeys.AppointmentEndpoint(Site.Car));
    }

    [Fact]
    public void The_headers_and_sentences_are_the_ones_clients_see()
    {
        Assert.Equal("Idempotency-Key", IdempotencyKeys.Header);
        Assert.Equal("Idempotent-Replayed", IdempotencyKeys.ReplayedHeader);
        Assert.Equal("The Idempotency-Key header must be one UUID.", IdempotencyKeys.BadKeyMessage);
        Assert.Equal("A replayed request needs an Idempotency-Key header.", IdempotencyKeys.MissingKeyMessage);
        Assert.Equal("This idempotency key was used for a different request.", IdempotencyKeys.DifferentRequestMessage);
    }
}
