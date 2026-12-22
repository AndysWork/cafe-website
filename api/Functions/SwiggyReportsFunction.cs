using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cafe.Api.Helpers;
using Cafe.Api.Models;
using Cafe.Api.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;

namespace Cafe.Api.Functions;

public sealed class SwiggyReportsFunction(AuthService auth, MongoService mongo, SwiggySalesPayoutInsightService parser, ILogger<SwiggyReportsFunction> log)
{
    [Function("ParseSwiggyReports")]
    public async Task<HttpResponseData> Parse([HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "reports/swiggy/insights")] HttpRequestData req)
    {
        try
        {
            var (authorized, user, _, denied) = await AuthorizationHelper.ValidateAdminRole(req, auth);
            if (!authorized) return denied!;
            var outlet = OutletHelper.GetOutletIdForAdmin(req, auth);
            if (string.IsNullOrWhiteSpace(outlet)) return await Error(req, HttpStatusCode.BadRequest, "Select an outlet first.");
            if (!req.Headers.TryGetValues("Content-Type", out var types)) return await Error(req, HttpStatusCode.BadRequest, "Upload the Swiggy CSV and annexure XLSX.");
            var boundary = Regex.Match(types.FirstOrDefault() ?? "", @"boundary=""?([^"";]+)", RegexOptions.IgnoreCase).Groups[1].Value;
            if (boundary.Length == 0) return await Error(req, HttpStatusCode.BadRequest, "Invalid multipart upload.");
            using var body = new MemoryStream(); await req.Body.CopyToAsync(body);
            var bytes = body.ToArray();
            if (bytes.Length > 30 * 1024 * 1024) return await Error(req, HttpStatusCode.BadRequest, "Each file must be at most 15 MB.");
            var marker = Encoding.UTF8.GetBytes("--" + boundary); var separator = Encoding.ASCII.GetBytes("\r\n\r\n");
            int Index(byte[] value, int start) { for (var i = start; i <= bytes.Length - value.Length; i++) { var j = 0; while (j < value.Length && bytes[i+j] == value[j]) j++; if (j == value.Length) return i; } return -1; }
            var files = new Dictionary<string, (string Name, byte[] Data)>(StringComparer.OrdinalIgnoreCase);
            var position = Index(marker, 0);
            while (position >= 0)
            {
                var headerStart = position + marker.Length; var headerEnd = Index(separator, headerStart);
                if (headerEnd < 0) break;
                var header = Encoding.UTF8.GetString(bytes, headerStart, headerEnd - headerStart);
                var field = Regex.Match(header, @"name=""([^""]+)""", RegexOptions.IgnoreCase).Groups[1].Value;
                var filename = Regex.Match(header, @"filename=""([^""]+)""", RegexOptions.IgnoreCase).Groups[1].Value;
                var next = Index(marker, headerEnd + separator.Length); var dataStart = headerEnd + separator.Length;
                var dataEnd = next < 0 ? bytes.Length : next - 2;
                if (filename.Length > 0 && dataEnd > dataStart)
                {
                    if (dataEnd - dataStart > 15 * 1024 * 1024) return await Error(req, HttpStatusCode.BadRequest, "Each file must be at most 15 MB.");
                    files[field] = (filename, bytes[dataStart..dataEnd]);
                }
                position = next;
            }
            if (!files.TryGetValue("orders", out var orders) || !orders.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                || !files.TryGetValue("annexure", out var annexure) || !annexure.Name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                return await Error(req, HttpStatusCode.BadRequest, "Upload both the Swiggy order CSV and annexure XLSX.");
            using var csv = new MemoryStream(orders.Data); using var xlsx = new MemoryStream(annexure.Data);
            var report = parser.Parse(csv, xlsx);
            var saved = await mongo.SaveSwiggyReportAsync(outlet, report, user ?? "system");
            var ok = req.CreateResponse(HttpStatusCode.OK);
            await ok.WriteAsJsonAsync(new { success = true, data = report, persisted = new { id = saved.Id, periodStartDate = report.StartDate, periodEndDate = report.EndDate, updatedAt = saved.UpdatedAt } });
            return ok;
        }
        catch (InvalidOperationException ex) { return await Error(req, HttpStatusCode.BadRequest, ex.Message); }
        catch (Exception ex) { log.LogError(ex, "Swiggy report parsing failed"); return await Error(req, HttpStatusCode.InternalServerError, "Failed to parse the Swiggy reports."); }
    }

    [Function("ListSwiggyReports")]
    public async Task<HttpResponseData> List([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "reports/swiggy/insights")] HttpRequestData req)
    {
        var (authorized, _, _, denied) = await AuthorizationHelper.ValidateAdminRole(req, auth);
        if (!authorized) return denied!;
        var outlet = OutletHelper.GetOutletIdForAdmin(req, auth);
        if (string.IsNullOrWhiteSpace(outlet)) return await Error(req, HttpStatusCode.BadRequest, "Select an outlet first.");
        var records = await mongo.GetSwiggyReportsAsync(outlet);
        var snapshots = records.Select(r => new { id = r.Id, periodStartDate = r.PeriodStartDate.ToString("yyyy-MM-dd"), periodEndDate = r.PeriodEndDate.ToString("yyyy-MM-dd"),
            updatedAt = r.UpdatedAt, parsedBy = r.ParsedBy, data = Read(r) }).ToList();
        var ok = req.CreateResponse(HttpStatusCode.OK); await ok.WriteAsJsonAsync(new { success = true, data = snapshots }); return ok;
    }

    [Function("SwiggyReportsRange")]
    public async Task<HttpResponseData> Range([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "reports/swiggy/insights/range")] HttpRequestData req)
    {
        var (authorized, _, _, denied) = await AuthorizationHelper.ValidateAdminRole(req, auth);
        if (!authorized) return denied!;
        var outlet = OutletHelper.GetOutletIdForAdmin(req, auth);
        if (string.IsNullOrWhiteSpace(outlet)) return await Error(req, HttpStatusCode.BadRequest, "Select an outlet first.");
        if (!IstDateHelper.TryParseIsoDate(req.Query["startDate"], out var start) || !IstDateHelper.TryParseIsoDate(req.Query["endDate"], out var end) || end < start)
            return await Error(req, HttpStatusCode.BadRequest, "Select a valid date range.");
        try
        {
            var report = parser.Range(await mongo.GetSwiggyReportsAsync(outlet, start, end), start, end);
            var ok = req.CreateResponse(HttpStatusCode.OK); await ok.WriteAsJsonAsync(new { success = true, data = report }); return ok;
        }
        catch (InvalidOperationException ex) { return await Error(req, HttpStatusCode.Conflict, ex.Message); }
    }

    [Function("DeleteSwiggyReports")]
    public async Task<HttpResponseData> Delete([HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "reports/swiggy/insights")] HttpRequestData req)
    {
        var (authorized, _, _, denied) = await AuthorizationHelper.ValidateAdminRole(req, auth);
        if (!authorized) return denied!;
        var outlet = OutletHelper.GetOutletIdForAdmin(req, auth);
        if (string.IsNullOrWhiteSpace(outlet)) return await Error(req, HttpStatusCode.BadRequest, "Select an outlet first.");
        if (!IstDateHelper.TryParseIsoDate(req.Query["startDate"], out var start) || !IstDateHelper.TryParseIsoDate(req.Query["endDate"], out var end) || end < start)
            return await Error(req, HttpStatusCode.BadRequest, "Select a valid date range.");
        var count = await mongo.DeleteSwiggyReportsAsync(outlet, start, end);
        var ok = req.CreateResponse(HttpStatusCode.OK); await ok.WriteAsJsonAsync(new { success = true, deletedCount = count }); return ok;
    }

    private static SwiggyReport? Read(SwiggyReportRecord record) => JsonSerializer.Deserialize<SwiggyReport>(record.Data.ToJson(
        new MongoDB.Bson.IO.JsonWriterSettings { OutputMode = MongoDB.Bson.IO.JsonOutputMode.RelaxedExtendedJson }));
    private static async Task<HttpResponseData> Error(HttpRequestData req, HttpStatusCode status, string message)
    { var response = req.CreateResponse(status); await response.WriteAsJsonAsync(new { success = false, error = message }); return response; }
}
