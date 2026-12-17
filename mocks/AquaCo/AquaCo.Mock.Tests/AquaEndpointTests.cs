using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AquaCo.Mock.Tests;

public class AquaEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();

    // Every test starts from a clean, fast, normal mock.
    public async Task InitializeAsync()
    {
        await _client.PostAsync("/admin/reset", null);
        await SetConfig(new { mode = "Normal", minDelayMs = 0, maxDelayMs = 0, errorCode = "3001", recordPaymentOnTimeout = true });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> SetConfig(object config) => _client.PostAsJsonAsync("/admin/config", config);

    private static string Envelope(string body) =>
        $"""<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/"><soap:Body>{body}</soap:Body></soap:Envelope>""";

    private async Task<(HttpStatusCode Status, string Xml)> Call(string body, string contentType = "text/xml")
    {
        var response = await _client.PostAsync("/soap/water", new StringContent(Envelope(body), Encoding.UTF8, contentType));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private Task<(HttpStatusCode Status, string Xml)> Pay(string txn, string subscriber, string amount) =>
        Call($"<SubmitPaymentRequest><TransactionId>{txn}</TransactionId><SubscriberNo>{subscriber}</SubscriberNo><PaidAmount>{amount}</PaidAmount></SubmitPaymentRequest>");

    [Fact]
    public async Task Health_ReturnsOk() =>
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health")).StatusCode);

    [Fact]
    public async Task Inquire_ReturnsBillWithAquaCoFieldNames()
    {
        var (status, xml) = await Call("<InquireBillRequest><SubscriberNo>7001001</SubscriberNo></InquireBillRequest>");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<ResultCode>0</ResultCode>", xml);
        Assert.Contains("<SubscriberName>Hoda Fathy</SubscriberName>", xml);
        Assert.Contains("<BillAmount>180.75</BillAmount>", xml);
    }

    [Fact]
    public async Task Inquire_UnknownSubscriber_Returns1001()
    {
        var (_, xml) = await Call("<InquireBillRequest><SubscriberNo>7009999</SubscriberNo></InquireBillRequest>");

        Assert.Contains("<ResultCode>1001</ResultCode>", xml);
    }

    [Fact]
    public async Task Pay_OK_ReturnsReceipt()
    {
        var (_, xml) = await Pay("PL-1", "7001001", "100.00");

        Assert.Contains("<ResultCode>0</ResultCode>", xml);
        Assert.Contains("<ReceiptNo>AQ-R-", xml);
    }

    [Fact]
    public async Task Pay_AboveBill_IsRejectedWith2001()
    {
        var (status, xml) = await Pay("PL-2", "7001001", "500.00");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<ResultCode>2001</ResultCode>", xml);
    }

    [Fact]
    public async Task Pay_SameTransactionTwice_SameReceipt_RecordedOnce()
    {
        var (_, first) = await Pay("PL-3", "7001001", "50.00");
        var (_, second) = await Pay("PL-3", "7001001", "50.00");

        Assert.Equal(first, second);
        var csv = await _client.GetStringAsync("/api/settlement");
        Assert.Equal(1, csv.Split('\n').Count(l => l.StartsWith("PL-3,")));
    }

    [Fact]
    public async Task Status_ReturnsPaid_OrNotFound()
    {
        await Pay("PL-4", "7001001", "50.00");

        var (_, found) = await Call("<GetPaymentStatusRequest><TransactionId>PL-4</TransactionId></GetPaymentStatusRequest>");
        var (_, missing) = await Call("<GetPaymentStatusRequest><TransactionId>NOPE</TransactionId></GetPaymentStatusRequest>");

        Assert.Contains("<PaymentState>PAID</PaymentState>", found);
        Assert.Contains("<ResultCode>1004</ResultCode>", missing);
    }

    [Fact]
    public async Task MalformedXml_Returns400Fault()
    {
        var response = await _client.PostAsync("/soap/water", new StringContent("<soap:Envelope><oops", Encoding.UTF8, "text/xml"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("<faultcode>soap:Client</faultcode>", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownOperation_Returns400Fault()
    {
        var (status, xml) = await Call("<DoMagicRequest/>");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Unknown operation", xml);
    }

    [Fact]
    public async Task JsonContentType_Returns415()
    {
        var response = await _client.PostAsync("/soap/water", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task FailMode_RefusesWithConfiguredCode_AndDoesNotRecord()
    {
        await SetConfig(new { mode = "Fail", errorCode = "3055" });

        var (status, xml) = await Pay("PL-5", "7001001", "10.00");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<ResultCode>3055</ResultCode>", xml);
        await SetConfig(new { mode = "Normal" });
        var (_, check) = await Call("<GetPaymentStatusRequest><TransactionId>PL-5</TransactionId></GetPaymentStatusRequest>");
        Assert.Contains("<ResultCode>1004</ResultCode>", check);
    }

    [Fact]
    public async Task DownMode_Returns503Fault()
    {
        await SetConfig(new { mode = "Down" });

        var (status, xml) = await Call("<InquireBillRequest><SubscriberNo>7001001</SubscriberNo></InquireBillRequest>");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Contains("<faultcode>soap:Server</faultcode>", xml);
    }

    [Fact]
    public async Task Settlement_ListsRecordedPayments()
    {
        await Pay("PL-6", "7001002", "25.50");

        var csv = await _client.GetStringAsync($"/api/settlement?date={DateTime.UtcNow:yyyy-MM-dd}");

        Assert.StartsWith("transactionId,receiptNo,subscriberNo,amount,paidAt\n", csv);
        Assert.Contains("PL-6,AQ-R-", csv);
        Assert.Contains(",7001002,25.50,", csv);
    }

    [Fact]
    public async Task Config_RejectsMinGreaterThanMax()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SetConfig(new { minDelayMs = 500, maxDelayMs = 100 })).StatusCode);
    }

    [Fact]
    public async Task Config_RejectsInvalidMode()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SetConfig(new { mode = "Banana" })).StatusCode);
    }
}
