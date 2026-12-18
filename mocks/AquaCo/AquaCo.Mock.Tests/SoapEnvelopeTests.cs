using AquaCo.Mock.Soap;

namespace AquaCo.Mock.Tests;

public class SoapEnvelopeTests
{
    private const string Valid =
        """
        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
          <soap:Body>
            <InquireBillRequest xmlns="http://aquaco.example/water"><SubscriberNo> 7001001 </SubscriberNo></InquireBillRequest>
          </soap:Body>
        </soap:Envelope>
        """;

    [Fact]
    public void TryParse_ValidEnvelope_ReturnsTheOperation()
    {
        Assert.True(SoapEnvelope.TryParse(Valid, out var operation, out _));

        Assert.Equal("InquireBillRequest", operation.Name.LocalName);
        Assert.Equal("7001001", SoapEnvelope.Field(operation, "SubscriberNo"));
    }

    [Fact]
    public void TryParse_MissingField_ReturnsNull()
    {
        SoapEnvelope.TryParse(Valid, out var operation, out _);

        Assert.Null(SoapEnvelope.Field(operation, "Nope"));
    }

    [Theory]
    [InlineData("<soap:Envelope><oops")]
    [InlineData("<NotAnEnvelope/>")]
    [InlineData("<Envelope><Header/></Envelope>")]
    [InlineData("<Envelope><Body/></Envelope>")]
    public void TryParse_BadInput_ReturnsFalseWithMessage(string xml)
    {
        Assert.False(SoapEnvelope.TryParse(xml, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void TryParse_RejectsDtd()
    {
        const string xxe = """<!DOCTYPE e [<!ENTITY x SYSTEM "file:///etc/passwd">]><Envelope><Body><Op>&x;</Op></Body></Envelope>""";

        Assert.False(SoapEnvelope.TryParse(xxe, out _, out _));
    }

    [Fact]
    public void Response_LeavesOutNullFields()
    {
        var xml = SoapEnvelope.Response("InquireBillResponse", ("ResultCode", "0"), ("BillNo", null));

        Assert.Contains("<ResultCode>0</ResultCode>", xml);
        Assert.DoesNotContain("BillNo", xml);
    }

    [Fact]
    public void Fault_ContainsCodeAndMessage()
    {
        var xml = SoapEnvelope.Fault("soap:Client", "bad");

        Assert.Contains("<faultcode>soap:Client</faultcode>", xml);
        Assert.Contains("<faultstring>bad</faultstring>", xml);
    }
}
