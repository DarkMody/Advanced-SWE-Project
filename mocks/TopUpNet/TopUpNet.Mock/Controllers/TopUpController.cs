using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using TopUpNet.Mock.Dtos;
using TopUpNet.Mock.Models;
using TopUpNet.Mock.Services;

namespace TopUpNet.Mock.Controllers;

/// <summary>TopUpNet API v1: REST/JSON, asynchronous. Accept now (202), final result later by callback.</summary>
[ApiController]
[Route("api/v1")]
public sealed class TopUpController(
    TopUpStore store,
    TopUpSettingsHolder settings,
    TopUpBehavior behavior,
    CallbackDispatcher dispatcher,
    TimeProvider clock) : ControllerBase
{
    // Egyptian mobile number: 01[0,1,2,5] followed by 8 digits.
    private static readonly Regex PhonePattern = new(@"^01[0125]\d{8}$", RegexOptions.Compiled);

    [HttpPost("topups")]
    public Task<IActionResult> Accept([FromBody] TopUpRequest request, CancellationToken ct) =>
        behavior.ExecuteAsync(isAccept: true, () => AcceptCore(request), ct);

    /// <summary>Status query: what PayLink uses to re-query an Unknown payment.</summary>
    [HttpGet("topups/{reference}")]
    public Task<IActionResult> Status(string reference, CancellationToken ct) =>
        behavior.ExecuteAsync(isAccept: false, () => StatusCore(reference), ct);

    /// <summary>The settlement file is a batch artefact: not affected by mode or delay.</summary>
    [HttpGet("settlement")]
    public IActionResult Settlement([FromQuery] string? date)
    {
        DateOnly day;
        if (string.IsNullOrWhiteSpace(date))
        {
            day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        }
        else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
        {
            return ApiErrors.Error(400, ErrorCodes.InvalidRequest, "date must be yyyy-MM-dd.");
        }

        var csv = new StringBuilder("reference,topUpNetReference,phoneNumber,amount,completedAt\n");
        foreach (var r in store.GetSettledForDate(day))
        {
            csv.Append(r.Reference).Append(',')
               .Append(r.TopUpNetReference).Append(',')
               .Append(r.PhoneNumber).Append(',')
               .Append(r.Amount.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
               .Append(r.CompleteAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
               .Append('\n');
        }

        return Content(csv.ToString(), "text/csv");
    }

    private IActionResult AcceptCore(TopUpRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Reference))
            return ApiErrors.Error(400, ErrorCodes.InvalidRequest, "reference is required.");

        if (request.PhoneNumber is null || !PhonePattern.IsMatch(request.PhoneNumber))
            return ApiErrors.Error(400, ErrorCodes.InvalidPhoneNumber, "phoneNumber must be an 11-digit Egyptian mobile number (010, 011, 012 or 015).");

        if (request.Amount is null)
            return ApiErrors.Error(400, ErrorCodes.InvalidRequest, "amount is required.");

        if (!Uri.TryCreate(request.CallbackUrl, UriKind.Absolute, out var callbackUri)
            || (callbackUri.Scheme != Uri.UriSchemeHttp && callbackUri.Scheme != Uri.UriSchemeHttps))
            return ApiErrors.Error(400, ErrorCodes.InvalidCallbackUrl, "callbackUrl must be an absolute http(s) URL.");

        var amount = request.Amount.Value;
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
        {
            return Ok(new TopUpResponse(TopUpStatuses.Rejected, request.Reference, null, null, null,
                ErrorCodes.InvalidAmount, "Amount must be greater than 0 with at most 2 decimals."));
        }

        var current = settings.Current;
        var result = store.Accept(request.Reference, request.PhoneNumber, amount, callbackUri.ToString(), current);

        // Same reference but different content is a client bug, not a retry.
        if (!result.Created && (result.Record.PhoneNumber != request.PhoneNumber || result.Record.Amount != amount))
            return ApiErrors.Error(409, ErrorCodes.ReferenceConflict, "This reference was already used with a different phone number or amount.");

        // Only a new top-up schedules a callback: a retried request must not cause a second one.
        if (result.Created && current.CallbackEnabled)
            dispatcher.Schedule(result.Record, current.CallbackDelayMs, current.DuplicateCallback);

        return Accepted(new TopUpResponse(
            TopUpStatuses.Accepted, result.Record.Reference, result.Record.TopUpNetReference, null, null, null, null));
    }

    private IActionResult StatusCore(string reference)
    {
        var record = store.Find(reference);
        if (record is null)
            return ApiErrors.Error(404, ErrorCodes.NotFound, $"No top-up with reference {reference}.");

        var status = record.StatusAt(clock.GetUtcNow());
        var final = status != TopUpStatuses.Accepted;

        return Ok(new TopUpResponse(
            status,
            record.Reference,
            record.TopUpNetReference,
            final ? record.FailureReason : null,
            final ? record.CompleteAt : null,
            null,
            null));
    }
}
