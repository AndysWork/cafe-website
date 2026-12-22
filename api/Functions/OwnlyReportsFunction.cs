using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;

namespace Cafe.Api.Functions;

public sealed class OwnlyReportsFunction(AuthService auth, MongoService mongo, OwnlySalesPayoutInsightService parser, ILogger<OwnlyReportsFunction> log)
{
    [Function("ParseOwnlyReports")]
    public async Task<HttpResponseData> Parse([HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "reports/ownly/insights")] HttpRequestData req)
    {
        try
        {
            var (authorized, user, _, denied) = await AuthorizationHelper.ValidateAdminRole(req, auth);
            if (!authorized) return denied!;
            var outlet = OutletHelper.GetOutletIdForAdmin(req, auth);
            if (string.IsNullOrWhiteSpace(outlet)) return await Error(req, HttpStatusCode.BadRequest, "Select an outlet first.");
            if (!req.Headers.TryGetValues("Content-Type", out var types)) return await Error(req, HttpStatusCode.BadRequest, "Upload an Ownly Past Orders XLSX file.");
            var type = types.FirstOrDefault() ?? "";
            var boundary = Regex.Match(type, @"boundary=""?([^"";]+)", RegexOptions.IgnoreCase).Groups[1].Value;
            if (boundary.Length == 0) return await Error(req, HttpStatusCode.BadRequest, "Invalid multipart upload.");
            using var body = new MemoryStream();
            await req.Body.CopyToAsync(body);
            var bytes = body.ToArray();
            if (bytes.Length > 15 * 1024 * 1024) return await Error(req, HttpStatusCode.BadRequest, "The file must be at most 15 MB.");
            var marker = Encoding.UTF8.GetBytes("--" + boundary);
            int Index(byte[] value, int start) { for (var i = start; i <= bytes.Length - value.Length; i++) { var j = 0; while (j < value.Length && bytes[i+j] == value[j]) j++; if (j == value.Length) return i; } return -1; }
            var separator = Encoding.ASCII.GetBytes("\r\n\r\n");
            var position = Index(marker, 0);
            while (position >= 0)
            {
                var headerStart = position + marker.Length;
                var headerEnd = Index(separator, headerStart);
                if (headerEnd < 0) break;
                var header = Encoding.UTF8.GetString(bytes, headerStart, headerEnd - headerStart);
                var filename = Regex.Match(header, @"filename=""([^""]+)""", RegexOptions.IgnoreCase).Groups[1].Value;
                var next = Index(marker, headerEnd + separator.Length);
                var dataStart = headerEnd + separator.Length;
                var dataEnd = next < 0 ? bytes.Length : next - 2;
                if (filename.Length > 0 && filename.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    using var file = new MemoryStream(bytes, dataStart, dataEnd - dataStart);
                    var report = parser.Parse(file, filename);
                    var saved = await mongo.SaveOwnlyReportAsync(outlet, report, user ?? "system");
                    var ok = req.CreateResponse(HttpStatusCode.OK);
                    await ok.WriteAsJsonAsync(new { success = true, data = report, persisted = new { id = saved.Id, periodStartDate = report.StartDate, periodEndDate = report.EndDate, updatedAt = saved.UpdatedAt } });
                    return ok;
                }
                position = next;
            }
            return await Error(req, HttpStatusCode.BadRequest, "Upload an Ownly Past Orders .xlsx file.");
        }
        catch (InvalidOperationException ex) { return await Error(req, HttpStatusCode.BadRequest, ex.Message); }
        catch (Exception ex) { log.LogError(ex, "Ownly report parsing failed"); return await Error(req, HttpStatusCode.InternalServerError, "Failed to parse the Ownly report."); }
    }

    [Function("ListOwnlyReports")]
    public async Task<HttpResponseData> List([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "reports/ownly/insights")] HttpRequestData req)
    {
        var (authorized, _, _, denied) = await AuthorizationHelper.ValidateAdminRole(req, auth);
        if (!authorized) return denied!;
        var outlet = OutletHelper.GetOutletIdForAdmin(req, auth);
        if (string.IsNullOrWhiteSpace(outlet)) return await Error(req, HttpStatusCode.BadRequest, "Select an outlet first.");
        var records = await mongo.GetOwnlyReportsAsync(outlet);
        var snapshots = records.Select(r => new { id = r.Id, periodStartDate = r.PeriodStartDate.ToString("yyyy-MM-dd"),
            periodEndDate = r.PeriodEndDate.ToString("yyyy-MM-dd"), updatedAt = r.UpdatedAt, parsedBy = r.ParsedBy,
            data = System.Text.Json.JsonSerializer.Deserialize<OwnlyReport>(r.Data.ToJson(new MongoDB.Bson.IO.JsonWriterSettings { OutputMode = MongoDB.Bson.IO.JsonOutputMode.RelaxedExtendedJson })) }).ToList();
        var ok = req.CreateResponse(HttpStatusCode.OK);
        await ok.WriteAsJsonAsync(new { success = true, data = snapshots });
        return ok;
    }

    [Function("OwnlyReportsRange")]
    public async Task<HttpResponseData> Range([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "reports/ownly/insights/range")] HttpRequestData req)
    {
        var (authorized, _, _, denied) = await AuthorizationHelper.ValidateAdminRole(req, auth);
        if (!authorized) return denied!;
        var outlet = OutletHelper.GetOutletIdForAdmin(req, auth);
        if (string.IsNullOrWhiteSpace(outlet)) return await Error(req, HttpStatusCode.BadRequest, "Select an outlet first.");
        if (!IstDateHelper.TryParseIsoDate(req.Query["startDate"], out var start) || !IstDateHelper.TryParseIsoDate(req.Query["endDate"], out var end) || end < start)
            return await Error(req, HttpStatusCode.BadRequest, "Select a valid date range.");
        try
        {
            var report = parser.Range(await mongo.GetOwnlyReportsAsync(outlet, start, end), start, end);
            var ok = req.CreateResponse(HttpStatusCode.OK);
            await ok.WriteAsJsonAsync(new { success = true, data = report });
            return ok;
        }
        catch (InvalidOperationException ex) { return await Error(req, HttpStatusCode.Conflict, ex.Message); }
    }

    [Function("DeleteOwnlyReports")]
    public async Task<HttpResponseData> Delete([HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "reports/ownly/insights")] HttpRequestData req)
    {
        var (authorized, _, _, denied) = await AuthorizationHelper.ValidateAdminRole(req, auth);
        if (!authorized) return denied!;
        var outlet = OutletHelper.GetOutletIdForAdmin(req, auth);
        if (string.IsNullOrWhiteSpace(outlet)) return await Error(req, HttpStatusCode.BadRequest, "Select an outlet first.");
        if (!IstDateHelper.TryParseIsoDate(req.Query["startDate"], out var start) || !IstDateHelper.TryParseIsoDate(req.Query["endDate"], out var end) || end < start)
            return await Error(req, HttpStatusCode.BadRequest, "Select a valid date range.");
        var count = await mongo.DeleteOwnlyReportsAsync(outlet, start, end);
        var ok = req.CreateResponse(HttpStatusCode.OK);
        await ok.WriteAsJsonAsync(new { success = true, deletedCount = count });
        return ok;
    }

    private static async Task<HttpResponseData> Error(HttpRequestData req, HttpStatusCode status, string message)
    {
        var response = req.CreateResponse(status);
        await response.WriteAsJsonAsync(new { success = false, error = message });
        return response;
    }
}
