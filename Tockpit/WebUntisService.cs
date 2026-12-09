using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Tockpit
{

    public class WebUntisLesson
    {
        public int Id { get; set; }
        public int Date { get; set; }
        public int StartTime { get; set; }
        public int EndTime { get; set; }
        public List<SubjectInfo> Subjects { get; set; } = new();
        public List<TeacherInfo> Teachers { get; set; } = new();
        public List<RoomInfo> Rooms { get; set; } = new();
        public List<ClassInfo> Classes { get; set; } = new();
        public string LessonType { get; set; } = "";
        public int Code { get; set; }
        public DateTime ParsedDate => DateTime.ParseExact(Date.ToString(), "yyyyMMdd", null);
        public TimeSpan ParsedStart => new TimeSpan(StartTime / 100, StartTime % 100, 0);
        public TimeSpan ParsedEnd => new TimeSpan(EndTime / 100, EndTime % 100, 0);
        public bool IsCancelled => Code == 1;
    }

    public class SubjectInfo { public int Id { get; set; } public string Name { get; set; } = ""; public string LongName { get; set; } = ""; }
    public class TeacherInfo { public int Id { get; set; } public string Name { get; set; } = ""; }
    public class RoomInfo { public int Id { get; set; } public string Name { get; set; } = ""; }
    public class ClassInfo { public int Id { get; set; } public string Name { get; set; } = ""; }

    public class ExamInfo
    {
        public int ExamId { get; set; }
        public string ExamType { get; set; } = "";
        public string SubjectName { get; set; } = "";
        public string TeacherNames { get; set; } = "";
        public DateTime Date { get; set; }
        public int StartTime { get; set; }
        public int EndTime { get; set; }
        public List<ClassInfo> Classes { get; set; } = new();
        public int LessonsBeforeExam { get; set; } = -1;
        public TimeSpan ParsedStart => new TimeSpan(StartTime / 100, StartTime % 100, 0);
        public TimeSpan ParsedEnd => new TimeSpan(EndTime / 100, EndTime % 100, 0);
        public string ClassNames => string.Join(", ", Classes.Select(c => c.Name));
    }

    public class ClassRegTopic
    {
        public int Id { get; set; }
        public int LsId { get; set; }
        public DateTime Date { get; set; }
        public int StartTime { get; set; }
        public int EndTime { get; set; }
        public string SubjectName { get; set; } = "";
        public List<ClassInfo> Classes { get; set; } = new();
        public string Topic { get; set; } = "";
        public int PeriodCount { get; set; } = 1;
        public bool HasTopic => !string.IsNullOrWhiteSpace(Topic);
        public TimeSpan ParsedStart => new TimeSpan(StartTime / 100, StartTime % 100, 0);
        public TimeSpan ParsedEnd => new TimeSpan(EndTime / 100, EndTime % 100, 0);
        public string ClassNames => string.Join(", ", Classes.Select(c => c.Name));
    }

    // Klasse (Type 1) oder Lehrkraft (Type 2) für die Belegt-Überlagerung im Stundenplan
    public class UntisElement
    {
        public int Id { get; set; }
        public int Type { get; set; }
        public string Name { get; set; } = "";
        public string LongName { get; set; } = "";
        public string Display => string.IsNullOrEmpty(LongName) ? Name : $"{Name} – {LongName}";
    }

    public class StudentInfo
    {
        public int Id { get; set; }
        public int PersonId { get; set; } // Login-Account-ID aus userIds[0] in classregpage (Foto-API nutzt die Schüler-Id, nicht diese)
        public string FirstName { get; set; } = "";
        public string LastName { get; set; } = "";
        public string FullName => $"{FirstName} {LastName}".Trim();
        public string Key { get; set; } = "";
        public Bitmap? Photo { get; set; }
        public bool IsAbsent { get; set; }  // ← NEU: aus classregpage "absent"-Feld
    }

    public class CachedStudent
    {
        public int Id { get; set; }
        public string FirstName { get; set; } = "";
        public string LastName { get; set; } = "";
        public string Key { get; set; } = "";
        public List<int> ClassIds { get; set; } = new();
    }

    public class StudentCacheFile
    {
        public DateTime LoadedAt { get; set; }
        public string School { get; set; } = "";
        public List<CachedStudent> Students { get; set; } = new();
    }

    public class WebUntisService
    {
        private readonly HttpClient _http;
        private string _rpcUrl = "";
        private string _base = "";
        private string _school = "";
        private int _personId = 0;
        private int _personType = 5;
        public int PersonId => _personId;
        public int PersonType => _personType;
        public string Server { get; private set; } = "";
        private string _jwt = "";
        private DateTime _jwtFetchedUtc = DateTime.MinValue;
        private string _tenantId = "";
        private string _savedUser = "";
        private string _savedPass = "";

        private static readonly string CachePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Tockpit", "students_cache.json");

        private static readonly string PhotoCacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Tockpit", "photo_cache");

        private readonly ConcurrentDictionary<int, Bitmap?> _photoCache = new();
        private (DateTime start, DateTime end)? _schoolYearRange;
        private DateTime _lastRpcOkUtc = DateTime.MinValue;
        public event Action<string>? OnProgress;

        public WebUntisService()
        {
            var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), UseCookies = true };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            _http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 Tockpit/1.0");
        }

        // ── Login ─────────────────────────────────────────────────────────────
        public async Task LoginAsync(string school, string server, string user, string pass)
        {
            _school = school;
            Server = server;
            _rpcUrl = $"https://{server}/WebUntis/jsonrpc.do?school={Uri.EscapeDataString(school)}";
            _base = $"https://{server}/WebUntis";
            _savedUser = user;
            _savedPass = pass;
            var resp = await RpcAsync(new
            {
                id = "login",
                method = "authenticate",
                @params = new { user, password = pass, client = "Tockpit" },
                jsonrpc = "2.0"
            });
            if (resp["error"] != null) throw new Exception($"Login: {resp["error"]?["message"]}");
            var r = resp["result"] ?? throw new Exception("Keine Server-Antwort.");
            _personId = r["personId"]?.Value<int>() ?? 0;
            _personType = r["personType"]?.Value<int>() ?? 5;
            await FetchJwtAsync();
            TeacherShortName = await FetchOwnTeacherShortNameAsync();
        }

        // Kürzel der angemeldeten Lehrkraft (z. B. "SH"), leer wenn nicht ermittelbar.
        public string TeacherShortName { get; private set; } = "";

        private async Task<string> FetchOwnTeacherShortNameAsync()
        {
            if (_personType != 2 || _personId <= 0) return "";
            try
            {
                var te = await RpcAsync(new { id = "me", method = "getTeachers", @params = new { }, jsonrpc = "2.0" });
                if (te["result"] is JArray ta)
                    foreach (var t in ta)
                        if (t["id"]?.Value<int>() == _personId)
                            return t["name"]?.ToString() ?? "";
            }
            catch { }
            return "";
        }

        private async Task FetchJwtAsync()
        {
            try
            {
                using var cts = new CancellationTokenSource(5000);
                var r = await _http.GetAsync($"{_base}/api/token/new", cts.Token);
                if (r.IsSuccessStatusCode)
                {
                    var body = (await r.Content.ReadAsStringAsync()).Trim().Trim('"');
                    if (!string.IsNullOrEmpty(body) && body.Contains('.'))
                    {
                        _jwt = body;
                        _jwtFetchedUtc = DateTime.UtcNow;
                        ExtractTenantIdFromJwt();
                    }
                }
            }
            catch { }
        }

        private void ExtractTenantIdFromJwt()
        {
            try
            {
                var parts = _jwt.Split('.');
                if (parts.Length < 2) return;
                var payload = parts[1].Replace('-', '+').Replace('_', '/');
                payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
                _tenantId = JObject.Parse(json)["tenant_id"]?.ToString() ?? "";
            }
            catch { }
        }

        private async Task<string> GetCsrfTokenAsync()
        {
            try
            {
                var url = $"{_base}/lessonlist.do?my=true&request.preventCache={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
                using var cts = new CancellationTokenSource(8000);
                var resp = await _http.GetAsync(url, cts.Token);
                var html = await resp.Content.ReadAsStringAsync();
                var m = System.Text.RegularExpressions.Regex.Match(html,
                    @"name=""_csrf""\s+value=""([^""]+)""");
                return m.Success ? m.Groups[1].Value : "";
            }
            catch { return ""; }
        }

        private async Task<(bool ok, string body)> PostExamCalendarAsync(
            string endpoint, object payload, string csrfToken, int timeoutMs = 12000)
        {
            try
            {
                var json = JsonConvert.SerializeObject(payload);
                var req = new HttpRequestMessage(HttpMethod.Post,
                    $"{_base}/api/examCalendar/{endpoint}")
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                req.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrfToken);
                if (!string.IsNullOrEmpty(_tenantId))
                    req.Headers.TryAddWithoutValidation("Tenant-Id", _tenantId);
                using var cts = new CancellationTokenSource(timeoutMs);
                var r = await _http.SendAsync(req, cts.Token);
                return (r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        // Meldet bei WebUntis ab (best effort) und vergisst die Zugangsdaten, damit
        // EnsureSessionAsync nicht still wieder anmeldet.
        public async Task LogoutAsync()
        {
            try
            {
                if (!string.IsNullOrEmpty(_rpcUrl))
                    await RpcAsync(new { id = "logout", method = "logout", @params = new { }, jsonrpc = "2.0" });
            }
            catch { }
            _savedUser = "";
            _savedPass = "";
            _jwt = "";
            _jwtFetchedUtc = DateTime.MinValue;
            _lastRpcOkUtc = DateTime.MinValue;
            _personId = 0;
            _personType = 5;
            TeacherShortName = "";
        }

        // Re-authenticates silently when session has expired (WebUntis ~30 min timeout).
        // Skips the probe round-trip when an RPC call succeeded within the last 10 minutes.
        public async Task<bool> EnsureSessionAsync()
        {
            if (string.IsNullOrEmpty(_savedUser) || string.IsNullOrEmpty(_rpcUrl)) return false;
            if (DateTime.UtcNow - _lastRpcOkUtc < TimeSpan.FromMinutes(10)) return true;
            try
            {
                var probe = await RpcAsync(new
                {
                    id = "probe",
                    method = "getLatestImportTime",
                    @params = new { },
                    jsonrpc = "2.0"
                });
                var errCode = probe["error"]?["code"]?.Value<int>() ?? 0;
                if (errCode != 0)
                {
                    var resp = await RpcAsync(new
                    {
                        id = "login",
                        method = "authenticate",
                        @params = new
                        {
                            user = _savedUser,
                            password = _savedPass,
                            client = "Tockpit"
                        },
                        jsonrpc = "2.0"
                    });
                    if (resp["error"] != null) return false;
                    await FetchJwtAsync();
                }
                return true;
            }
            catch
            {
                try
                {
                    var resp = await RpcAsync(new
                    {
                        id = "login",
                        method = "authenticate",
                        @params = new
                        {
                            user = _savedUser,
                            password = _savedPass,
                            client = "Tockpit"
                        },
                        jsonrpc = "2.0"
                    });
                    if (resp["error"] != null) return false;
                    await FetchJwtAsync();
                    return true;
                }
                catch { return false; }
            }
        }

        public string GetUserInfo() => $"ID: {_personId}, Typ: {(_personType == 2 ? "Lehrkraft" : "Schüler")}";
        public bool HasJwt => !string.IsNullOrEmpty(_jwt);

        // ── Timetable ─────────────────────────────────────────────────────────
        public Task<List<WebUntisLesson>> GetTimetableForWeekAsync(DateTime weekStart)
            => GetTimetableForRangeAsync(weekStart, weekStart.AddDays(6));

        public Task<List<WebUntisLesson>> GetTimetableForRangeAsync(DateTime start, DateTime end)
            => GetTimetableForElementAsync(_personId, _personType, start, end);

        // Stundenplan eines beliebigen Elements (nicht nur der eigene) — dieselbe RPC wie
        // oben, nur mit anderem element.id/type. Laut API-Doku 2.6 für Lehrer-Accounts auch
        // für fremde Klassen/Lehrer erlaubt (bereits genutzt in ScanClassStudentsAsync, type=1
        // = Klasse); hier für den Stundenplan-Browser (TimetableBrowserWindow).
        public async Task<List<WebUntisLesson>> GetTimetableForElementAsync(int elementId, int elementType, DateTime start, DateTime end)
        {
            if (elementId == 0) throw new Exception("Element-ID fehlt.");
            var resp = await RpcAsync(new
            {
                id = "tt",
                method = "getTimetable",
                @params = new
                {
                    options = new
                    {
                        startDate = start.ToString("yyyyMMdd"),
                        endDate = end.ToString("yyyyMMdd"),
                        element = new { id = elementId, type = elementType },
                        showSubstText = true,
                        showInfo = true,
                        showBooking = true,
                        klasseFields = new[] { "id", "name" },
                        roomFields = new[] { "id", "name" },
                        subjectFields = new[] { "id", "name", "longname" },
                        teacherFields = new[] { "id", "name" }
                    }
                },
                jsonrpc = "2.0"
            });
            // -7004 "no allowed date": JSON-RPC ist für diesen Zeitraum (noch) nicht freigegeben,
            // die Weboberfläche (REST) zeigt ihn aber schon — dann tageweise über REST v2 laden.
            if (resp["error"]?["code"]?.Value<int>() == NoAllowedDateCode && (end - start).TotalDays <= 31)
                return await GetTimetableViaRestAsync(elementId, elementType, start, end);
            if (resp["error"] != null) throw new Exception($"{resp["error"]?["message"]}");
            var lessons = new List<WebUntisLesson>();
            if (resp["result"] is not JArray data) return lessons;
            foreach (var item in data)
            {
                var l = new WebUntisLesson
                {
                    Id = item["id"]?.Value<int>() ?? 0,
                    Date = item["date"]?.Value<int>() ?? 0,
                    StartTime = item["startTime"]?.Value<int>() ?? 0,
                    EndTime = item["endTime"]?.Value<int>() ?? 0,
                    Code = ParseCode(item["code"]),
                    LessonType = item["lstype"]?.ToString() ?? ""
                };
                if (item["su"] is JArray su) foreach (var s in su) l.Subjects.Add(new() { Id = s["id"]?.Value<int>() ?? 0, Name = s["name"]?.ToString() ?? "", LongName = s["longname"]?.ToString() ?? "" });
                if (item["te"] is JArray te) foreach (var t in te) l.Teachers.Add(new() { Id = t["id"]?.Value<int>() ?? 0, Name = t["name"]?.ToString() ?? "" });
                if (item["ro"] is JArray ro) foreach (var r2 in ro) l.Rooms.Add(new() { Id = r2["id"]?.Value<int>() ?? 0, Name = r2["name"]?.ToString() ?? "" });
                if (item["kl"] is JArray kl) foreach (var c in kl) l.Classes.Add(new() { Id = c["id"]?.Value<int>() ?? 0, Name = c["name"]?.ToString() ?? "" });
                lessons.Add(l);
            }
            return lessons;
        }

        // ── Belegt-Überlagerung (fremde Klassen/Lehrer) ──────────────────────
        // getKlassen / getTeachers: für Lehrer-Accounts erlaubt (BULME getestet Okt. 2026).
        public async Task<List<UntisElement>> GetOverlayCandidatesAsync()
        {
            var list = new List<UntisElement>();
            var kl = await RpcAsync(new { id = "kl", method = "getKlassen", @params = new { }, jsonrpc = "2.0" });
            if (kl["result"] is JArray ka)
                foreach (var k in ka)
                    if (k["active"]?.Value<bool>() != false)
                        list.Add(new UntisElement { Id = k["id"]?.Value<int>() ?? 0, Type = 1, Name = k["name"]?.ToString() ?? "", LongName = k["longName"]?.ToString() ?? "" });
            var te = await RpcAsync(new { id = "te", method = "getTeachers", @params = new { }, jsonrpc = "2.0" });
            if (te["result"] is JArray ta)
                foreach (var t in ta)
                    if (t["active"]?.Value<bool>() != false)
                        list.Add(new UntisElement { Id = t["id"]?.Value<int>() ?? 0, Type = 2, Name = t["name"]?.ToString() ?? "",
                            LongName = $"{t["longName"]} {t["foreName"]}".Trim() });
            return list.Where(e => e.Id > 0).OrderBy(e => e.Name).ToList();
        }

        // Schüler-Stammdaten-Export ("Student_<Klasse>_<Zeitstempel>.xls") über das alte
        // reports.do-Backend — Auth wie classregpage.do (JSESSIONID-Cookie, kein JWT nötig).
        // 2-Schritt-Ablauf (per HAR-Export ermittelt, Nov. 2026): Schritt 1 erzeugt den Report
        // serverseitig und liefert ein JSON mit "reportParams" (Download-Ticket); Schritt 2 hängt
        // diesen Query-String unverändert an denselben Endpunkt und liefert die xls-Binärdaten.
        public async Task<byte[]?> DownloadStudentAddressXlsAsync(int klasseId)
        {
            await EnsureSessionAsync();
            try
            {
                var genUrl = $"{_base}/reports.do?name=StudentAddress&format=xls&klasseId={klasseId}&studentsForDate=true&context=klasseId";
                var genReq = new HttpRequestMessage(HttpMethod.Get, genUrl);
                genReq.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (!string.IsNullOrEmpty(_tenantId))
                    genReq.Headers.TryAddWithoutValidation("Tenant-Id", _tenantId);
                using var cts1 = new CancellationTokenSource(15000);
                var genResp = await _http.SendAsync(genReq, cts1.Token);
                var genJson = await genResp.Content.ReadAsStringAsync();
                var reportParams = JObject.Parse(genJson)["data"]?["reportParams"]?.ToString();
                if (string.IsNullOrEmpty(reportParams)) return null;

                var dlUrl = $"{_base}/reports.do?{reportParams}";
                using var cts2 = new CancellationTokenSource(15000);
                var dlResp = await _http.GetAsync(dlUrl, cts2.Token);
                if (!dlResp.IsSuccessStatusCode) return null;
                return await dlResp.Content.ReadAsByteArrayAsync();
            }
            catch { return null; }
        }

        private const int NoAllowedDateCode = -7004;

        // Eigener Stundenplan über REST v2 calendar-entry/detail — liefert IDs (Klasse/Fach/Raum/
        // Lehrer) und pro Block die Einzelperioden (singleEntries, Id = ttid wie bei getTimetable).
        // Der Endpunkt liefert pro Aufruf NUR den Tag von startDateTime, daher ein Aufruf pro Tag.
        private async Task<List<WebUntisLesson>> GetTimetableViaRestAsync(int elementId, int elementType, DateTime start, DateTime end)
        {
            await FetchJwtAsync(); // JWT ist nur ~15 Min gültig
            var days = Enumerable.Range(0, (end.Date - start.Date).Days + 1).Select(i => start.Date.AddDays(i)).ToList();
            var sem = new SemaphoreSlim(4);
            var perDay = await Task.WhenAll(days.Select(async day =>
            {
                await sem.WaitAsync();
                try
                {
                    var url = $"{_base}/api/rest/view/v2/calendar-entry/detail?elementId={elementId}&elementType={elementType}" +
                              $"&startDateTime={day:yyyy-MM-dd}T00:00:00&endDateTime={day:yyyy-MM-dd}T23:59:00";
                    var (ok, body, status) = await GetRestAsync(url, 10000);
                    if (!ok) throw new Exception($"REST-Stundenplan {day:dd.MM.}: {(int)status} {body}");
                    return ParseCalendarEntries(JObject.Parse(body)["calendarEntries"] as JArray ?? new JArray());
                }
                finally { sem.Release(); }
            }));
            return perDay.SelectMany(l => l).OrderBy(l => l.Date).ThenBy(l => l.StartTime).ToList();
        }

        private static List<WebUntisLesson> ParseCalendarEntries(JArray entries)
        {
            static int Hhmm(string? iso) => DateTime.TryParse(iso, out var dt) ? dt.Hour * 100 + dt.Minute : 0;
            static int Ymd(string? iso) => DateTime.TryParse(iso, out var dt) ? int.Parse(dt.ToString("yyyyMMdd")) : 0;
            static bool NotRemoved(JToken t) => t["status"]?.ToString() != "REMOVED";

            var lessons = new List<WebUntisLesson>();
            foreach (var e in entries)
            {
                var status = e["status"]?.ToString() ?? "";
                var type = e["type"]?.ToString() ?? "";
                var template = new WebUntisLesson
                {
                    Code = status == "CANCELLED" ? 1 : status == "TAKING_PLACE" ? 0 : 2,
                    LessonType = type switch { "BREAK_SUPERVISION" => "bs", "OFFICE_HOUR" => "oh", _ => "ls" }
                };
                if (e["subject"] is JObject su && su.HasValues)
                    template.Subjects.Add(new() { Id = su["id"]?.Value<int>() ?? 0, Name = su["shortName"]?.ToString() ?? "", LongName = su["longName"]?.ToString() ?? "" });
                foreach (var t in (e["teachers"] as JArray ?? new JArray()).Where(NotRemoved))
                    template.Teachers.Add(new() { Id = t["id"]?.Value<int>() ?? 0, Name = t["shortName"]?.ToString() ?? "" });
                foreach (var r in (e["rooms"] as JArray ?? new JArray()).Where(NotRemoved))
                    template.Rooms.Add(new() { Id = r["id"]?.Value<int>() ?? 0, Name = r["shortName"]?.ToString() ?? "" });
                foreach (var k in e["klasses"] as JArray ?? new JArray())
                    template.Classes.Add(new() { Id = k["id"]?.Value<int>() ?? 0, Name = k["shortName"]?.ToString() ?? "" });

                // Doppelstunden kommen als ein Block mit mehreren singleEntries — wie bei
                // getTimetable eine WebUntisLesson pro Periode erzeugen (MergeAdjacentLessons fasst zusammen).
                var singles = (e["singleEntries"] as JArray)?.ToList() ?? new List<JToken>();
                if (singles.Count == 0) singles.Add(e);
                foreach (var se in singles)
                    lessons.Add(new WebUntisLesson
                    {
                        Id = se["id"]?.Value<int>() ?? 0,
                        Date = Ymd(se["startDateTime"]?.ToString()),
                        StartTime = Hhmm(se["startDateTime"]?.ToString()),
                        EndTime = Hhmm(se["endDateTime"]?.ToString()),
                        // Einzelperiode kann eigenen Status haben (z. B. nur 2. Hälfte entfällt)
                        Code = se["status"]?.ToString() is { Length: > 0 } st
                            ? (st == "CANCELLED" ? 1 : st == "TAKING_PLACE" ? 0 : 2)
                            : template.Code,
                        LessonType = template.LessonType,
                        Subjects = template.Subjects, Teachers = template.Teachers,
                        Rooms = template.Rooms, Classes = template.Classes
                    });
            }
            return lessons.Where(l => l.Date > 0).ToList();
        }

        // Nur Zeiten (Datum + von/bis) einer Klasse/Lehrkraft, ohne entfallene Stunden und
        // ohne Gangaufsichten. REST v1 timetable/entries (wie Weboberfläche) statt JSON-RPC,
        // weil JSON-RPC neue Stundenplan-Wochen oft noch mit "no allowed date" sperrt.
        public async Task<List<(DateTime Date, int Start, int End, string Info)>> GetBusyTimesAsync(UntisElement el, DateTime start, DateTime end)
        {
            if (string.IsNullOrEmpty(_jwt) || DateTime.UtcNow - _jwtFetchedUtc > TimeSpan.FromMinutes(10))
                await FetchJwtAsync();
            var resourceType = el.Type == 1 ? "CLASS" : "TEACHER";
            var url = $"{_base}/api/rest/view/v1/timetable/entries?start={start:yyyy-MM-dd}&end={end:yyyy-MM-dd}&format=1" +
                      $"&resourceType={resourceType}&resources={el.Id}&timetableType=STANDARD&layout=START_TIME";
            var (ok, body, status) = await GetRestAsync(url, 10000);
            if (!ok) throw new Exception($"{(int)status} {body}");
            var result = new List<(DateTime, int, int, string)>();
            foreach (var day in JObject.Parse(body)["days"] as JArray ?? new JArray())
                foreach (var g in day["gridEntries"] as JArray ?? new JArray())
                {
                    if (g["status"]?.ToString() == "CANCELLED" || g["type"]?.ToString() == "BREAK_SUPERVISION") continue;
                    if (!DateTime.TryParse(g["duration"]?["start"]?.ToString(), out var s) ||
                        !DateTime.TryParse(g["duration"]?["end"]?.ToString(), out var e)) continue;
                    result.Add((s.Date, s.Hour * 100 + s.Minute, e.Hour * 100 + e.Minute, EntryInfo(g)));
                }
            return result;
        }

        // "Klasse Fach Raum" eines REST-Stundeneintrags. Die Elemente stecken in position1..n
        // jeweils als { current: { type, shortName }, removed: ... } – nur "current" zählt.
        private static string EntryInfo(JToken g)
        {
            try { return EntryInfoCore(g); }
            catch { return ""; }   // unbekanntes Format → nur das Band ohne Beschriftung
        }

        private static string EntryInfoCore(JToken g)
        {
            var found = new Dictionary<string, List<string>>();
            foreach (var p in g.Children<JProperty>().Where(p => p.Name.StartsWith("position")))
                foreach (var item in (p.Value as JArray ?? new JArray()).OfType<JObject>())
                {
                    // "current" ist bei entfernten Elementen null (JValue) – Indexer würde dort werfen
                    var cur = item["current"] as JObject;
                    var type = cur?["type"]?.ToString();
                    var name = cur?["shortName"]?.ToString();
                    if (string.IsNullOrEmpty(type) || string.IsNullOrEmpty(name)) continue;
                    if (!found.TryGetValue(type, out var list)) found[type] = list = new();
                    if (!list.Contains(name)) list.Add(name);
                }
            return string.Join(" ", new[] { "CLASS", "SUBJECT", "ROOM" }
                .Where(found.ContainsKey).Select(t => string.Join(",", found[t])));
        }

        // Reads the real school-year boundaries from WebUntis. getTimetable rejects any
        // startDate/endDate pair that straddles two school-year records, so a guessed
        // Sept-Aug range can fail if the school's actual year ends earlier (e.g. in July).
        public async Task<(DateTime start, DateTime end)> GetCurrentSchoolYearRangeAsync()
        {
            if (_schoolYearRange is { } cachedRange) return cachedRange;
            try
            {
                var resp = await RpcAsync(new { id = "sy", method = "getCurrentSchoolyear", @params = new { }, jsonrpc = "2.0" });
                var r = resp["result"];
                var s = r?["startDate"]?.ToString();
                var e = r?["endDate"]?.ToString();
                if (!string.IsNullOrEmpty(s) && !string.IsNullOrEmpty(e))
                {
                    _schoolYearRange = (DateTime.ParseExact(s, "yyyyMMdd", null), DateTime.ParseExact(e, "yyyyMMdd", null));
                    return _schoolYearRange.Value;
                }
            }
            catch { }
            var today = DateTime.Today;
            var fallbackStart = today.Month >= 9
                ? new DateTime(today.Year, 9, 1)
                : new DateTime(today.Year - 1, 9, 1);
            return (fallbackStart, fallbackStart.AddMonths(11).AddDays(-1));
        }

        // Fetches every lesson of the current school year, month by month to avoid overly
        // large single responses. Includes cancelled lessons — caller filters.
        public async Task<List<WebUntisLesson>> GetSchoolYearLessonsAsync()
        {
            var (syStart, syEnd) = await GetCurrentSchoolYearRangeAsync();

            var all = new List<WebUntisLesson>();
            var cursor = syStart;
            while (cursor <= syEnd)
            {
                var chunkEnd = new DateTime(cursor.Year, cursor.Month, DateTime.DaysInMonth(cursor.Year, cursor.Month));
                if (chunkEnd > syEnd) chunkEnd = syEnd;
                Progress($"⏳ Lade Stunden {cursor:MM.yyyy}...");
                var lessons = await GetTimetableForRangeAsync(cursor, chunkEnd);
                all.AddRange(lessons);
                cursor = chunkEnd.AddDays(1);
            }
            return all.OrderBy(l => l.Date).ThenBy(l => l.StartTime).ToList();
        }

        // Fetches Ferien (holiday) date ranges via the standard JSON-RPC "getHolidays"
        // method, used to tell real school breaks apart from days this teacher simply
        // has no lessons on. Returns an empty list if the call fails for any reason.
        public async Task<List<(DateTime Start, DateTime End)>> GetHolidaysAsync()
        {
            var result = new List<(DateTime, DateTime)>();
            try
            {
                var resp = await RpcAsync(new { id = "hol", method = "getHolidays", @params = new { }, jsonrpc = "2.0" });
                if (resp["result"] is JArray arr)
                {
                    foreach (var h in arr)
                    {
                        var s = h["startDate"]?.ToString();
                        var e = h["endDate"]?.ToString();
                        if (DateTime.TryParseExact(s, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var sd) &&
                            DateTime.TryParseExact(e, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var ed))
                            result.Add((sd, ed));
                    }
                }
            }
            catch { }
            return result;
        }

        // Gauss'sches Osterdatum — Basis für die beweglichen österreichischen Feiertage.
        private static DateTime EasterSunday(int year)
        {
            int a = year % 19, b = year / 100, c = year % 100;
            int d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3;
            int h = (19 * a + b - d - g + 15) % 30;
            int i = c / 4, k = c % 4;
            int l = (32 + 2 * e + 2 * i - h - k) % 7;
            int m = (a + 11 * h + 22 * l) / 451;
            int month = (h + l - 7 * m + 114) / 31;
            int day = (h + l - 7 * m + 114) % 31 + 1;
            return new DateTime(year, month, day);
        }

        // Gesetzliche österreichische Feiertage, inkl. der beweglichen (Ostern-basierten).
        // Viele davon liegen bereits in den Ferienblöcken von getHolidays, aber einzelne
        // (Staatsfeiertag, Christi Himmelfahrt, Nationalfeiertag, Allerheiligen, ...) nicht
        // — die müssen trotzdem aus den "Schultag ohne Stunde"-Platzhaltern rausfallen.
        private static HashSet<DateTime> GetAustrianPublicHolidays(int year)
        {
            var easter = EasterSunday(year);
            return new HashSet<DateTime>
            {
                new DateTime(year, 1, 1),   // Neujahr
                new DateTime(year, 1, 6),   // Heilige Drei Könige
                easter.AddDays(1),          // Ostermontag
                new DateTime(year, 5, 1),   // Staatsfeiertag
                easter.AddDays(39),         // Christi Himmelfahrt
                easter.AddDays(50),         // Pfingstmontag
                easter.AddDays(60),         // Fronleichnam
                new DateTime(year, 8, 15),  // Mariä Himmelfahrt
                new DateTime(year, 10, 26), // Nationalfeiertag
                new DateTime(year, 11, 1),  // Allerheiligen
                new DateTime(year, 12, 8),  // Mariä Empfängnis
                new DateTime(year, 12, 25), // Christtag
                new DateTime(year, 12, 26), // Stefanitag
            };
        }

        // Every weekday (Mon-Fri) of the current school year that is neither a Ferien day,
        // nor a gesetzlicher Feiertag, nor already covered by heldLessons — used by the year
        // export to add a placeholder row for teaching days without lessons of their own.
        public async Task<List<DateTime>> GetTeachingDaysWithoutLessonsAsync(IEnumerable<WebUntisLesson> heldLessons)
        {
            var (syStart, syEnd) = await GetCurrentSchoolYearRangeAsync();
            var holidays = await GetHolidaysAsync();
            var lessonDates = heldLessons.Select(l => l.ParsedDate.Date).ToHashSet();

            var publicHolidays = new HashSet<DateTime>();
            for (int y = syStart.Year; y <= syEnd.Year; y++)
                publicHolidays.UnionWith(GetAustrianPublicHolidays(y));

            var result = new List<DateTime>();
            for (var d = syStart.Date; d <= syEnd.Date; d = d.AddDays(1))
            {
                if (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday) continue;
                if (lessonDates.Contains(d)) continue;
                if (publicHolidays.Contains(d)) continue;
                if (holidays.Any(h => d >= h.Start.Date && d <= h.End.Date)) continue;
                result.Add(d);
            }
            return result;
        }

        // ── Get Students ──────────────────────────────────────────────────────
        // Liefert die Liste ohne Fotos — Fotos lädt der Aufrufer danach via LoadPhotosAsync,
        // damit die Anzeige nicht auf die Foto-Downloads warten muss.
        public async Task<(List<StudentInfo> students, string source)>
            GetStudentsForLessonAsync(WebUntisLesson lesson)
        {
            var classIds = lesson.Classes.Select(c => c.Id).ToHashSet();

            // ── Strategy 1: classregpage.do ───────────────────────────────
            var (pageStudents, ttid) = await GetClassregStudentsAsync(lesson);
            if (pageStudents.Count > 0)
            {
                foreach (var cls in lesson.Classes)
                    if (cls.Id > 0) SaveToCache(pageStudents, cls.Id);
                return (pageStudents, $"Klassenregister (ttid={ttid})");
            }

            // ── Strategy 2: Cache ─────────────────────────────────────────
            var cache = LoadCache();
            var cached = cache?.Students
                .Where(s => s.ClassIds.Any(cid => classIds.Contains(cid)))
                .Select(s => new StudentInfo { Id = s.Id, FirstName = s.FirstName, LastName = s.LastName, Key = s.Key })
                .OrderBy(s => s.LastName).ThenBy(s => s.FirstName)
                .ToList() ?? new();
            if (cached.Count > 0) return (cached, $"Cache ({cached.Count})");

            // ── Strategy 3: Exam endpoint ─────────────────────────────────
            var examStudents = await GetStudentsFromExamsAsync(classIds);
            if (examStudents.Count > 0)
                return (examStudents, $"Prüfungs-API ({string.Join(", ", lesson.Classes.Select(c => c.Name))})");

            // ── Strategy 4: Timetable scan ────────────────────────────────
            foreach (var cls in lesson.Classes)
            {
                Progress($"⏳ Scanne Klasse {cls.Name}...");
                var scanned = await ScanClassStudentsAsync(cls.Id, lesson.Date);
                if (scanned.Count > 0)
                {
                    SaveToCache(scanned, cls.Id);
                    return (scanned, $"Stundenplan-Scan ({cls.Name}, {scanned.Count} Schüler)");
                }
            }
            return (new List<StudentInfo>(), "Keine Schüler gefunden – bitte Cache aufbauen");
        }

        // classregpage zuerst direkt mit lesson.Id (= ttid laut API-Doku 4.1); der
        // REST-Call für weitere Period-IDs läuft nur noch, wenn das nichts liefert.
        private async Task<(List<StudentInfo> students, int ttid)> GetClassregStudentsAsync(WebUntisLesson lesson)
        {
            var students = await GetStudentsFromClassregPageAsync(lesson.Id);
            if (students.Count > 0) return (students, lesson.Id);
            foreach (var ttid in await GetPeriodIdsForLessonAsync(lesson))
            {
                if (ttid == lesson.Id) continue;
                students = await GetStudentsFromClassregPageAsync(ttid);
                if (students.Count > 0) return (students, ttid);
            }
            return (new List<StudentInfo>(), 0);
        }

        // Gets additional period IDs (ttid) for a lesson via REST timetable/entries.
        // lesson.Id selbst ist bereits die primäre ttid und wird hier nicht mehr geliefert.
        private async Task<List<int>> GetPeriodIdsForLessonAsync(WebUntisLesson lesson)
        {
            var ids = new List<int>();
            try
            {
                var date = lesson.ParsedDate;
                var url = $"{_base}/api/rest/view/v1/timetable/entries?start={date:yyyy-MM-dd}&end={date:yyyy-MM-dd}&format=1&resourceType=TEACHER&resources={_personId}&timetableType=MY_TIMETABLE&layout=START_TIME";
                var (ok, body, _) = await GetRestAsync(url, 6000);
                if (ok)
                {
                    var obj = JObject.Parse(body);
                    if (obj["days"] is JArray days)
                        foreach (var day in days)
                            if (day["gridEntries"] is JArray entries)
                                foreach (var entry in entries)
                                    if (entry["ids"] is JArray entryIds)
                                    {
                                        var startStr = entry["duration"]?["start"]?.ToString() ?? "";
                                        if (startStr.Contains("T"))
                                        {
                                            var dt = DateTime.Parse(startStr);
                                            if (dt.Hour * 100 + dt.Minute == lesson.StartTime)
                                                foreach (var id in entryIds)
                                                {
                                                    var pid = id.Value<int>();
                                                    if (!ids.Contains(pid)) ids.Add(pid);
                                                }
                                        }
                                    }
                }
            }
            catch { }
            return ids;
        }

        // Fetches classregpage.do HTML and extracts the embedded students JSON.
        // Parsing per Bracket-Counter — laut API-Doku 4.4 der einzig verlässliche Weg,
        // da die students-Objekte selbst verschachtelte Objekte/Arrays enthalten.
        private async Task<List<StudentInfo>> GetStudentsFromClassregPageAsync(int ttid)
        {
            try
            {
                var url = $"{_base}/classregpage.do?ttid={ttid}&isBlockSelected=true&request.preventCache={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
                using var cts = new CancellationTokenSource(8000);
                var r = await _http.GetAsync(url, cts.Token);
                if (!r.IsSuccessStatusCode) return new();
                var html = await r.Content.ReadAsStringAsync();
                var decoded = System.Net.WebUtility.HtmlDecode(html);

                var startIdx = decoded.IndexOf("\"students\":[");
                if (startIdx < 0) startIdx = decoded.IndexOf("\"students\": [");
                if (startIdx < 0) return new();
                var arrStart = decoded.IndexOf('[', startIdx);
                int depth = 0, end = -1;
                for (int i = arrStart; i < decoded.Length; i++)
                {
                    if (decoded[i] == '[') depth++;
                    else if (decoded[i] == ']') { depth--; if (depth == 0) { end = i; break; } }
                }
                if (end <= arrStart) return new();

                var arr = JArray.Parse(decoded.Substring(arrStart, end - arrStart + 1));
                var list = new List<StudentInfo>();
                foreach (var s in arr)
                {
                    var id = s["id"]?.Value<int>() ?? 0;
                    var firstName = s["foreName"]?.ToString() ?? "";
                    var lastName = s["longName"]?.ToString() ?? "";
                    var personId = s["userIds"] is JArray ua && ua.Count > 0
                                     ? ua[0].Value<int>() : 0;
                    var isAbsent = s["absent"]?.Value<bool>() ?? false;
                    if (id == 0 && string.IsNullOrEmpty(lastName)) continue;
                    list.Add(new StudentInfo
                    {
                        Id = id,
                        PersonId = personId,
                        FirstName = firstName,
                        LastName = lastName,
                        IsAbsent = isAbsent
                    });
                }
                return list.OrderBy(s => s.LastName).ThenBy(s => s.FirstName).ToList();
            }
            catch { return new(); }
        }

        private static List<StudentInfo> ParseRpcStudents(JArray arr)
        {
            var list = new List<StudentInfo>();
            foreach (var s in arr)
            {
                var id = s["id"]?.Value<int>() ?? 0;
                var firstName = s["foreName"]?.ToString() ?? s["firstName"]?.ToString() ?? "";
                var lastName = s["longName"]?.ToString() ?? s["lastName"]?.ToString() ?? s["name"]?.ToString() ?? "";
                var key = s["key"]?.ToString() ?? "";
                if (id == 0 && string.IsNullOrEmpty(lastName)) continue;
                list.Add(new StudentInfo { Id = id, FirstName = firstName, LastName = lastName, Key = key });
            }
            return list.OrderBy(s => s.LastName).ThenBy(s => s.FirstName).ToList();
        }

        private void SaveToCache(List<StudentInfo> students, int classId)
        {
            try
            {
                var cache = LoadCache() ?? new StudentCacheFile { School = _school, LoadedAt = DateTime.Now, Students = new() };
                foreach (var s in students)
                {
                    var ex = cache.Students.FirstOrDefault(c => c.Id == s.Id);
                    if (ex != null) { if (!ex.ClassIds.Contains(classId)) ex.ClassIds.Add(classId); }
                    else cache.Students.Add(new CachedStudent { Id = s.Id, FirstName = s.FirstName, LastName = s.LastName, Key = s.Key, ClassIds = new() { classId } });
                }
                cache.LoadedAt = DateTime.Now;
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                File.WriteAllText(CachePath, JsonConvert.SerializeObject(cache));
            }
            catch { }
        }

        private async Task<List<StudentInfo>> ScanClassStudentsAsync(int classId, int lessonDate)
        {
            try
            {
                var date = DateTime.ParseExact(lessonDate.ToString(), "yyyyMMdd", null);
                var monday = date.AddDays(-(((int)date.DayOfWeek - 1 + 7) % 7));
                var startStr = monday.ToString("yyyyMMdd");
                var endStr = monday.AddDays(6).ToString("yyyyMMdd");

                var ttResp = await RpcAsync(new
                {
                    id = "ctt",
                    method = "getTimetable",
                    @params = new
                    {
                        options = new
                        {
                            startDate = startStr,
                            endDate = endStr,
                            element = new { id = classId, type = 1 }
                        }
                    },
                    jsonrpc = "2.0"
                });
                var classLessonIds = new HashSet<int>();
                if (ttResp["result"] is JArray ttArr)
                    foreach (var l in ttArr) { var lid = l["id"]?.Value<int>() ?? 0; if (lid > 0) classLessonIds.Add(lid); }
                if (classLessonIds.Count == 0) return new();

                Progress($"⏳ {classLessonIds.Count} Lektionen. Lade Schülerliste...");

                var allResp = await RpcAsync(new { id = "st2", method = "getStudents", @params = new { }, jsonrpc = "2.0" });
                var candidates = new List<(int id, string fn, string ln, string key)>();
                if (allResp["result"] is JArray sArr)
                    foreach (var s in sArr)
                    {
                        var sid = s["id"]?.Value<int>() ?? 0;
                        if (sid > 5000)
                            candidates.Add((sid, s["foreName"]?.ToString() ?? "",
                                s["longName"]?.ToString() ?? s["name"]?.ToString() ?? "",
                                s["key"]?.ToString() ?? ""));
                    }

                var rng = new Random(classId);
                candidates = candidates.OrderBy(_ => rng.Next()).ToList();
                Progress($"⏳ Scanne {candidates.Count} Schüler (15 parallel)...");

                var result = new List<StudentInfo>();
                int batchSize = 15;
                for (int i = 0; i < candidates.Count && result.Count < 40; i += batchSize)
                {
                    var batch = candidates.Skip(i).Take(batchSize).ToList();
                    var batchTasks = batch.Select(async student =>
                    {
                        try
                        {
                            using var cts = new CancellationTokenSource(2500);
                            var body = JsonConvert.SerializeObject(new
                            {
                                id = $"sc{student.id}",
                                method = "getTimetable",
                                @params = new
                                {
                                    options = new
                                    {
                                        startDate = startStr,
                                        endDate = endStr,
                                        element = new { id = student.id, type = 5 }
                                    }
                                },
                                jsonrpc = "2.0"
                            });
                            var r = await _http.PostAsync(_rpcUrl,
                                new StringContent(body, Encoding.UTF8, "application/json"), cts.Token);
                            if (!r.IsSuccessStatusCode) return (StudentInfo?)null;
                            var res = JObject.Parse(await r.Content.ReadAsStringAsync());
                            if (res["result"] is not JArray lArr) return null;
                            if (lArr.Any(l => classLessonIds.Contains(l["id"]?.Value<int>() ?? -1)))
                                return new StudentInfo { Id = student.id, FirstName = student.fn, LastName = student.ln, Key = student.key };
                        }
                        catch { }
                        return null;
                    });

                    var batchResults = await Task.WhenAll(batchTasks);
                    result.AddRange(batchResults.Where(s => s != null)!);
                    Progress($"⏳ {result.Count} Schüler ({i + batchSize}/{candidates.Count} geprüft)...");
                }
                return result.OrderBy(s => s.LastName).ThenBy(s => s.FirstName).ToList();
            }
            catch { return new(); }
        }

        private async Task<List<StudentInfo>> GetStudentsFromExamsAsync(HashSet<int> classIds)
        {
            try
            {
                var (ok, body, _) = await GetRestAsync($"{_base}/api/rest/view/v1/exams");
                if (!ok || string.IsNullOrWhiteSpace(body)) return new();

                var obj = JObject.Parse(body);
                var exams = (obj["exams"] as JArray) ?? new JArray();
                var studentMap = new Dictionary<int, StudentInfo>();

                foreach (var exam in exams)
                {
                    var examClasses = exam["classes"] as JArray;
                    if (examClasses == null || examClasses.Count == 0) continue;
                    bool match = examClasses.Any(c =>
                        c is JObject co && classIds.Contains(co["id"]?.Value<int>() ?? 0));
                    if (!match) continue;

                    var students = exam["students"] as JArray;
                    if (students == null) continue;

                    foreach (var s in students)
                    {
                        var id = s["id"]?.Value<int>() ?? 0;
                        if (id == 0 || studentMap.ContainsKey(id)) continue;
                        var lastName = s["longName"]?.ToString() ?? "";
                        var firstName = "";
                        var display = s["displayName"]?.ToString() ?? "";
                        var spaceIdx = display.IndexOf(' ');
                        if (spaceIdx > 0) firstName = display[(spaceIdx + 1)..];
                        var key = s["shortName"]?.ToString() ?? "";
                        studentMap[id] = new StudentInfo { Id = id, FirstName = firstName, LastName = lastName, Key = key };
                    }
                }
                return studentMap.Values.OrderBy(s => s.LastName).ThenBy(s => s.FirstName).ToList();
            }
            catch { return new(); }
        }

        // ── Cache ─────────────────────────────────────────────────────────────
        public (bool exists, string info) GetCacheInfo()
        {
            try
            {
                if (!File.Exists(CachePath)) return (false, "Kein Cache vorhanden");
                var f = JsonConvert.DeserializeObject<StudentCacheFile>(File.ReadAllText(CachePath));
                if (f?.School != _school) return (false, "Cache gehört zu anderer Schule");
                int assigned = f.Students.Count(s => s.ClassIds.Count > 0);
                return (true, $"{f.Students.Count} Schüler ({assigned} mit Klasse), geladen {f.LoadedAt:dd.MM.yyyy HH:mm}");
            }
            catch { return (false, "Cache-Fehler"); }
        }

        public StudentCacheFile? LoadCache()
        {
            try
            {
                if (!File.Exists(CachePath)) return null;
                var f = JsonConvert.DeserializeObject<StudentCacheFile>(File.ReadAllText(CachePath));
                return f?.School == _school ? f : null;
            }
            catch { return null; }
        }

        // Finds the first lesson on or after assignedDate that matches the Moodle course
        // by BOTH class name AND subject (inverse of FindMoodleCourse in MainWindow).
        // Returns: attendance dict (FullName → isAbsent) + the lesson date actually used.
        // Exceptions propagate to the caller for proper error surfacing.
        public async Task<(Dictionary<string, bool> Attendance, DateTime? LessonDate)>
            GetAttendanceForFirstLessonAfterAsync(DateTime assignedDate, string? courseNameHint)
        {
            var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            var courseName = (courseNameHint ?? "").ToUpperInvariant();
            var courseTokens = courseName
                .Split(new[] { '_', '.', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            bool LessonMatches(WebUntisLesson l)
            {
                // Klasse: class name muss im Kursnamen vorkommen
                bool classMatch = l.Classes.Any(c => courseName.Contains(c.Name.ToUpperInvariant()));

                // Fach: subject name (mit und ohne _N-Suffix) muss als Token im Kursnamen vorkommen
                var subjects   = l.Subjects.Select(s => s.Name.ToUpperInvariant()).ToList();
                var subjBases  = subjects
                    .Select(s => System.Text.RegularExpressions.Regex.Replace(s, @"_\d+$", ""))
                    .Where(s => s.Length >= 2)
                    .ToList();
                bool subjectMatch = subjects.Any(s => courseName.Contains(s))
                                 || subjBases.Any(b => courseTokens.Contains(b));

                return classMatch && subjectMatch;
            }

            // Montag der Woche, in der die Aufgabe erstellt wurde
            int dow = (int)assignedDate.DayOfWeek;
            var weekStart = assignedDate.Date.AddDays(dow == 0 ? -6 : -(dow - 1));

            WebUntisLesson? target = null;
            for (int week = 0; week < 4 && target == null; week++)
            {
                var lessons = await GetTimetableForWeekAsync(weekStart.AddDays(week * 7));
                var candidates = lessons
                    .Where(l => !l.IsCancelled && l.ParsedDate >= assignedDate.Date)
                    .OrderBy(l => l.Date).ThenBy(l => l.StartTime)
                    .ToList();

                // Bevorzuge exakten Klasse+Fach-Treffer; Fallback: erste Stunde der Woche
                target = string.IsNullOrWhiteSpace(courseNameHint)
                    ? candidates.FirstOrDefault()
                    : candidates.FirstOrDefault(LessonMatches)
                   ?? candidates.FirstOrDefault(l => l.Classes.Any(c =>
                          courseName.Contains(c.Name.ToUpperInvariant())));
            }

            if (target == null) return (result, null);

            var (students, _) = await GetClassregStudentsAsync(target);
            foreach (var s in students)
                if (!result.ContainsKey(s.FullName))
                    result[s.FullName] = s.IsAbsent;
            return (result, target.ParsedDate);
        }

        public async Task BuildCacheAsync()
        {
            Progress("Lade alle Schüler...");
            var all = new List<CachedStudent>();
            var resp = await RpcAsync(new { id = "st", method = "getStudents", @params = new { }, jsonrpc = "2.0" });
            if (resp["result"] is JArray arr)
                foreach (var item in arr)
                    all.Add(new CachedStudent
                    {
                        Id = item["id"]?.Value<int>() ?? 0,
                        FirstName = item["foreName"]?.ToString() ?? "",
                        LastName = item["longName"]?.ToString() ?? item["name"]?.ToString() ?? "",
                        Key = item["key"]?.ToString() ?? ""
                    });

            Progress($"{all.Count} Schüler. Ermittle Klassen...");

            var myClassIds = new HashSet<int>();
            try
            {
                var tt = await RpcAsync(new
                {
                    id = "mtt",
                    method = "getTimetable",
                    @params = new
                    {
                        options = new
                        {
                            startDate = DateTime.Today.ToString("yyyyMMdd"),
                            endDate = DateTime.Today.AddDays(30).ToString("yyyyMMdd"),
                            element = new { id = _personId, type = _personType },
                            klasseFields = new[] { "id" }
                        }
                    },
                    jsonrpc = "2.0"
                });
                if (tt["result"] is JArray lessons)
                    foreach (var l in lessons)
                        if (l["kl"] is JArray kls)
                            foreach (var k in kls) { var kid = k["id"]?.Value<int>() ?? 0; if (kid > 0) myClassIds.Add(kid); }
            }
            catch { }

            Progress($"{myClassIds.Count} Klassen. Lade Schüler-Stundenpläne...");
            int targetPerClass = 40;
            var classCount = myClassIds.ToDictionary(id => id, _ => 0);
            var sem = new SemaphoreSlim(12); int fetched = 0;
            var rng = new Random(1); var shuffled = all.OrderBy(_ => rng.Next()).ToList();
            var cts = new CancellationTokenSource();
            var startDate = DateTime.Today.ToString("yyyyMMdd");
            var endDate = DateTime.Today.AddDays(7).ToString("yyyyMMdd");

            await Task.WhenAll(shuffled.Select(async student => {
                if (cts.IsCancellationRequested) return;
                if (myClassIds.Count > 0 && classCount.Values.All(c => c >= targetPerClass)) { cts.Cancel(); return; }
                try { await sem.WaitAsync(cts.Token); } catch { return; }
                try
                {
                    using var tcts = new CancellationTokenSource(3000);
                    var body = JsonConvert.SerializeObject(new
                    {
                        id = $"s{student.Id}",
                        method = "getTimetable",
                        @params = new { options = new { startDate, endDate, element = new { id = student.Id, type = 5 }, klasseFields = new[] { "id" } } },
                        jsonrpc = "2.0"
                    });
                    var r = await _http.PostAsync(_rpcUrl, new StringContent(body, Encoding.UTF8, "application/json"), tcts.Token);
                    if (r.IsSuccessStatusCode)
                    {
                        var res = JObject.Parse(await r.Content.ReadAsStringAsync());
                        if (res["result"] is JArray lArr)
                            foreach (var l in lArr)
                                if (l["kl"] is JArray kls)
                                    foreach (var k in kls)
                                    {
                                        var kid = k["id"]?.Value<int>() ?? 0;
                                        if (kid > 0 && !student.ClassIds.Contains(kid))
                                        {
                                            student.ClassIds.Add(kid);
                                            lock (classCount) { if (classCount.ContainsKey(kid)) classCount[kid]++; }
                                        }
                                    }
                    }
                    int f = Interlocked.Increment(ref fetched);
                    if (f % 100 == 0) Progress($"Klassenzuordnung: {f}/{all.Count}...");
                }
                catch { }
                finally { try { sem.Release(); } catch { } }
            }));

            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, JsonConvert.SerializeObject(new StudentCacheFile
            {
                LoadedAt = DateTime.Now,
                School = _school,
                Students = all
            }));
            Progress($"✅ Cache: {all.Count} Schüler, {all.Count(s => s.ClassIds.Count > 0)} mit Klasse.");
        }

        // ── Exams ─────────────────────────────────────────────────────────────
        public async Task<List<ExamInfo>> GetExamsAsync()
        {
            try
            {
                // Step 1: CSRF token from lessonlist.do HTML
                var csrf = await GetCsrfTokenAsync();
                if (string.IsNullOrEmpty(csrf)) return new();

                // Step 2: School year date range (echte Grenzen via getCurrentSchoolyear,
                // nicht geratenes Sep-Aug — siehe CLAUDE.md/API-Doku)
                var (syStart, syEnd) = await GetCurrentSchoolYearRangeAsync();
                var dateRange = new
                {
                    name = "", id = -1, type = "CURRENT_SCHOOLYEAR",
                    endDate   = int.Parse(syEnd.ToString("yyyyMMdd")),
                    startDate = int.Parse(syStart.ToString("yyyyMMdd")),
                    restrictToSchoolyear = true
                };

                // Step 3: All lessons for this teacher
                var (lessonsOk, lessonsJson) = await PostExamCalendarAsync("lessons",
                    new { teacher = _personId, selectedDateRange = dateRange }, csrf);
                if (!lessonsOk || string.IsNullOrWhiteSpace(lessonsJson)) return new();

                var lessonsData = JObject.Parse(lessonsJson)["data"]?["lessons"] as JArray
                                  ?? new JArray();

                // Only regular (non-special) lessons
                var regularLessons = lessonsData
                    .Where(l => l["specialLesson"]?.Value<bool>() == false)
                    .Select(l => (
                        id:      l["id"]?.Value<int>() ?? 0,
                        label:   l["label"]?.ToString() ?? "",
                        klassen: (l["klassen"] as JArray)?.Select(k => k.Value<int>()).ToArray()
                                 ?? Array.Empty<int>(),
                        timeMap: l["timeMap"] as JObject
                    ))
                    .Where(l => l.id > 0)
                    .ToList();

                // Step 4: Fetch calendar for each lesson in parallel (max 4 concurrent)
                var examMap = new Dictionary<string, ExamInfo>();
                var sem = new SemaphoreSlim(4);

                await Task.WhenAll(regularLessons.Select(async lesson =>
                {
                    await sem.WaitAsync();
                    try
                    {
                        var (ok, calJson) = await PostExamCalendarAsync("calendar", new
                        {
                            examType        = -1,
                            teacher         = _personId,
                            lesson          = lesson.id,
                            selectedDateRange = dateRange,
                            student         = -1,
                            targetExamType  = 2,
                            allClasses      = true,
                            klassen         = lesson.klassen.Take(1).ToArray()
                        }, csrf, timeoutMs: 20000);

                        if (!ok || string.IsNullOrWhiteSpace(calJson)) return;

                        var timetable = JObject.Parse(calJson)["data"]?["timetable"] as JObject;
                        if (timetable == null) return;

                        foreach (var dateProp in timetable.Properties())
                        {
                            if (!DateTime.TryParseExact(dateProp.Name, "yyyyMMdd",
                                null, System.Globalization.DateTimeStyles.None, out var examDate)) continue;

                            var dayObj = dateProp.Value as JObject;
                            if (dayObj?["hasTeachersExam"]?.Value<bool>() != true) continue;

                            foreach (var exam in (dayObj["exams"] as JArray) ?? new JArray())
                            {
                                if (exam["teachers"]?.Value<bool>() != true) continue;
                                var eid = exam["id"]?.Value<int>() ?? 0;
                                var key = $"{eid}_{dateProp.Name}";

                                var timeEntry = lesson.timeMap?[dateProp.Name] as JObject;
                                var classNames = exam["classNames"]?.ToString() ?? lesson.label;

                                // Count lesson dates remaining between now and exam date;
                                // heutige Stunden zählen nur, wenn sie noch nicht begonnen haben.
                                var cutoff = examDate.Date;
                                var refDay = DateTime.Today;
                                var nowHhmm = DateTime.Now.Hour * 100 + DateTime.Now.Minute;
                                var lessonsLeft = -1;
                                if (lesson.timeMap != null)
                                {
                                    lessonsLeft = 0;
                                    foreach (var p in lesson.timeMap.Properties())
                                    {
                                        if (!DateTime.TryParseExact(p.Name, "yyyyMMdd",
                                            null, System.Globalization.DateTimeStyles.None, out var d)) continue;
                                        if (d.Date < refDay || d.Date >= cutoff) continue;
                                        if (d.Date == refDay)
                                        {
                                            var st = (p.Value as JObject)?["startTime"]?.Value<int>() ?? 0;
                                            if (st < nowHhmm) continue;
                                        }
                                        lessonsLeft++;
                                    }
                                }

                                // Duplikate (gleiche Prüfung über mehrere Lektionen) nur
                                // überspringen — kein return, das würde die restlichen
                                // Termine dieser Lektion verwerfen.
                                lock (examMap)
                                {
                                    if (!examMap.ContainsKey(key))
                                        examMap[key] = new ExamInfo
                                        {
                                            ExamId            = eid,
                                            ExamType          = exam["examTypeName"]?.ToString() ?? "",
                                            SubjectName       = exam["subject"]?.ToString() ?? lesson.label,
                                            Date              = examDate,
                                            StartTime         = timeEntry?["startTime"]?.Value<int>() ?? 0,
                                            EndTime           = timeEntry?["endTime"]?.Value<int>() ?? 0,
                                            Classes           = classNames.Split(',')
                                                                 .Select(cn => new ClassInfo { Name = cn.Trim() })
                                                                 .ToList(),
                                            LessonsBeforeExam = lessonsLeft
                                        };
                                }
                            }
                        }
                    }
                    catch { }
                    finally { sem.Release(); }
                }));

                return examMap.Values.OrderBy(e => e.Date).ThenBy(e => e.StartTime).ToList();
            }
            catch { return new(); }
        }

        // ── Prüfungen ganzer Klassen (für "Freie Tage") ──────────────────────
        // examCalendar/calendar braucht eine Lektion des Lehrers; mit klassen=[id] und
        // allClasses=true liefert es alle Prüfungen dieser Klasse (auch anderer Lehrer),
        // erkennbar an exams[].targetClass. Daher nur Klassen wählbar, die man selbst
        // unterrichtet. Klassen-Id → eine Lektions-Id dieser Klasse:
        private Dictionary<int, int> _classExamLessons = new();

        // Eigene Unterrichtstermine je (Klassen-Id, Datum): Fach-Kürzel (lessons[].label) + Zeit
        // aus timeMap. Damit erkennt der Prüfungskalender Prüfungen, die ein Kollege bei
        // gemeinsam unterrichteten Stunden unter seinem Namen eingetragen hat.
        public Dictionary<(int classId, DateTime date), List<(string subject, int start, int end)>> MyLessonSlots { get; private set; } = new();

        public async Task<List<ClassInfo>> GetTeacherClassesAsync()
        {
            var csrf = await GetCsrfTokenAsync();
            if (string.IsNullOrEmpty(csrf)) return new();
            var (lessonsOk, lessonsJson) = await PostExamCalendarAsync("lessons",
                new { teacher = _personId, selectedDateRange = await ExamDateRangeAsync() }, csrf);
            if (!lessonsOk || string.IsNullOrWhiteSpace(lessonsJson)) return new();

            var map = new Dictionary<int, int>();
            var labels = new Dictionary<int, string>();
            var slots = new Dictionary<(int, DateTime), List<(string, int, int)>>();
            foreach (var l in JObject.Parse(lessonsJson)["data"]?["lessons"] as JArray ?? new JArray())
            {
                if (l["specialLesson"]?.Value<bool>() != false) continue;
                var lid = l["id"]?.Value<int>() ?? 0;
                var klassen = (l["klassen"] as JArray)?.Select(k => k.Value<int>()).ToList() ?? new();
                if (lid <= 0) continue;
                foreach (var k in klassen) map.TryAdd(k, lid);
                if (klassen.Count == 1) labels.TryAdd(klassen[0], l["subLabel"]?.ToString() ?? "");

                var subject = l["label"]?.ToString() ?? "";
                foreach (var p in (l["timeMap"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                {
                    if (!DateTime.TryParseExact(p.Name, "yyyyMMdd", null,
                        System.Globalization.DateTimeStyles.None, out var d)) continue;
                    var st = (p.Value as JObject)?["startTime"]?.Value<int>() ?? 0;
                    var et = (p.Value as JObject)?["endTime"]?.Value<int>() ?? 0;
                    foreach (var k in klassen)
                    {
                        if (!slots.TryGetValue((k, d), out var list)) slots[(k, d)] = list = new();
                        list.Add((subject, st, et));
                    }
                }
            }
            _classExamLessons = map;
            MyLessonSlots = slots;

            var names = new Dictionary<int, string>();
            try
            {
                var resp = await RpcAsync(new { id = "kl", method = "getKlassen", @params = new { }, jsonrpc = "2.0" });
                foreach (var k in resp["result"] as JArray ?? new JArray())
                    names[k["id"]?.Value<int>() ?? 0] = k["name"]?.ToString() ?? "";
            }
            catch { }

            return map.Keys
                .Select(id => new ClassInfo
                {
                    Id = id,
                    Name = names.TryGetValue(id, out var n) && n != "" ? n
                         : labels.TryGetValue(id, out var lb) && lb != "" ? lb : $"#{id}"
                })
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // Alle Prüfungen (aller Lehrer) einer Klasse im aktuellen Schuljahr.
        // GetTeacherClassesAsync() muss vorher gelaufen sein.
        public async Task<List<ExamInfo>> GetClassExamsAsync(ClassInfo cls)
        {
            if (!_classExamLessons.TryGetValue(cls.Id, out var lessonId)) return new();
            var csrf = await GetCsrfTokenAsync();
            if (string.IsNullOrEmpty(csrf)) return new();
            var (ok, calJson) = await PostExamCalendarAsync("calendar", new
            {
                examType          = -1,
                teacher           = _personId,
                lesson            = lessonId,
                selectedDateRange = await ExamDateRangeAsync(),
                student           = -1,
                targetExamType    = 2,
                allClasses        = true,
                klassen           = new[] { cls.Id }
            }, csrf, timeoutMs: 20000);
            if (!ok || string.IsNullOrWhiteSpace(calJson)) return new();

            var result = new Dictionary<string, ExamInfo>();
            var timetable = JObject.Parse(calJson)["data"]?["timetable"] as JObject;
            foreach (var dateProp in timetable?.Properties() ?? Enumerable.Empty<JProperty>())
            {
                if (!DateTime.TryParseExact(dateProp.Name, "yyyyMMdd",
                    null, System.Globalization.DateTimeStyles.None, out var examDate)) continue;
                foreach (var exam in (dateProp.Value as JObject)?["exams"] as JArray ?? new JArray())
                {
                    if (exam["targetClass"]?.Value<bool>() != true) continue;
                    var eid = exam["id"]?.Value<int>() ?? 0;
                    result.TryAdd($"{eid}_{dateProp.Name}", new ExamInfo
                    {
                        ExamId       = eid,
                        ExamType     = exam["examTypeName"]?.ToString() ?? "",
                        SubjectName  = exam["subject"]?.ToString() ?? "",
                        TeacherNames = exam["teacherNames"]?.ToString() ?? "",
                        Date         = examDate,
                        Classes      = new List<ClassInfo> { cls }
                    });
                }
            }
            return result.Values.OrderBy(e => e.Date).ToList();
        }

        private async Task<object> ExamDateRangeAsync()
        {
            var (syStart, syEnd) = await GetCurrentSchoolYearRangeAsync();
            return new
            {
                name = "", id = -1, type = "CURRENT_SCHOOLYEAR",
                endDate   = int.Parse(syEnd.ToString("yyyyMMdd")),
                startDate = int.Parse(syStart.ToString("yyyyMMdd")),
                restrictToSchoolyear = true
            };
        }

        // Ferien + gesetzliche Feiertage des aktuellen Schuljahres als einzelne Tage.
        public async Task<HashSet<DateTime>> GetSchoolFreeDaysAsync()
        {
            var (syStart, syEnd) = await GetCurrentSchoolYearRangeAsync();
            var holidays = await GetHolidaysAsync();
            var result = new HashSet<DateTime>();
            for (int y = syStart.Year; y <= syEnd.Year; y++)
                result.UnionWith(GetAustrianPublicHolidays(y));
            foreach (var (s, e) in holidays)
                for (var d = s.Date; d <= e.Date; d = d.AddDays(1))
                    result.Add(d);
            return result;
        }

        // ── Klassenbuch-Lehrstoff ────────────────────────────────────────────
        // POST /api/rest/view/v2/classreg-overview — Auth wie REST v1 (JWT + Tenant-Id),
        // Body {"dateRange":{"start":"yyyy-MM-dd","end":"yyyy-MM-dd"},"teacherId":<personId>}.
        // Kein CSRF nötig (JWT statt Session-Cookie-Auth wie examCalendar). Siehe
        // WebUntis_API_Dokumentation.md Abschnitt "classreg-overview" für Details/HAR-Fund.
        public async Task<List<ClassRegTopic>> GetClassRegTopicsAsync(DateTime start, DateTime end)
        {
            try
            {
                if (string.IsNullOrEmpty(_jwt) || string.IsNullOrEmpty(_tenantId)) return new();

                var payload = new
                {
                    dateRange = new { start = start.ToString("yyyy-MM-dd"), end = end.ToString("yyyy-MM-dd") },
                    teacherId = _personId
                };
                var req = new HttpRequestMessage(HttpMethod.Post, $"{_base}/api/rest/view/v2/classreg-overview")
                {
                    Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _jwt);
                req.Headers.TryAddWithoutValidation("Tenant-Id", _tenantId);

                using var cts = new CancellationTokenSource(15000);
                var r = await _http.SendAsync(req, cts.Token);
                if (!r.IsSuccessStatusCode) return new();

                var json = JObject.Parse(await r.Content.ReadAsStringAsync());
                var periods = json["periods"] as JArray ?? new JArray();
                var result = new List<ClassRegTopic>();
                foreach (var p in periods)
                {
                    // Perioden ohne Lehrstoff-Text werden NICHT übersprungen (Topic = ""),
                    // damit die Lücke im Lehrstoff-Fenster als "nicht eingetragen" markiert
                    // werden kann — siehe LehrstoffWindow.
                    var topic = p["topic"]?.ToString() ?? "";
                    var dateInt = p["date"]?.Value<int>() ?? 0;
                    if (dateInt == 0) continue;
                    result.Add(new ClassRegTopic
                    {
                        Id = p["id"]?.Value<int>() ?? 0,
                        LsId = p["lsId"]?.Value<int>() ?? 0,
                        Date = DateTime.ParseExact(dateInt.ToString(), "yyyyMMdd", null),
                        StartTime = p["startTime"]?.Value<int>() ?? 0,
                        EndTime = p["endTime"]?.Value<int>() ?? 0,
                        SubjectName = p["subject"]?["el"]?["name"]?.ToString() ?? "",
                        Classes = (p["classes"] as JArray)?.Select(c => new ClassInfo
                        {
                            Id = c["el"]?["id"]?.Value<int>() ?? 0,
                            Name = c["el"]?["name"]?.ToString() ?? ""
                        }).ToList() ?? new(),
                        Topic = topic.Trim()
                    });
                }
                return result.OrderBy(t => t.Date).ThenBy(t => t.StartTime).ToList();
            }
            catch { return new(); }
        }

        // Deep-Link in die neue Angular-Web-UI, der direkt das Klassenbuch-Panel der
        // angegebenen Stunde öffnet (Pfad-Segmente: periodId/personId/elementType/start/end/true,
        // Query ?date=&entityId= wird von der App selbst auf den Wochenmontag normalisiert —
        // welcher Wert dort steht ist unerheblich, siehe api-webuntis-bekannte-endpunkte-Memo).
        // Gefunden durch den Nutzer selbst (nicht aus der App-Navigation ableitbar, siehe dortiger
        // Kommentar zu fehlendem URL-State in der neuen UI).
        public string GetLessonDetailsUrl(ClassRegTopic topic)
        {
            var start = (topic.Date.Date + topic.ParsedStart).ToString("yyyy-MM-ddTHH:mm:ss");
            var end = (topic.Date.Date + topic.ParsedEnd).ToString("yyyy-MM-ddTHH:mm:ss");
            var dateParam = topic.Date.ToString("yyyy-MM-dd");
            return $"https://{Server}/timetable/my-teacher/lessonDetails/{topic.Id}/{_personId}/{_personType}/{start}/{end}/true?date={dateParam}&entityId={_personId}";
        }

        // ── Diagnose ──────────────────────────────────────────────────────────
        public async Task<string> DiagnoseStudentsAsync(WebUntisLesson lesson)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== DIAGNOSE: Stunde ID {lesson.Id} ===");
            sb.AppendLine($"Datum: {lesson.ParsedDate:dd.MM.yyyy} {lesson.ParsedStart:hh\\:mm}–{lesson.ParsedEnd:hh\\:mm}");
            sb.AppendLine($"Klassen: {string.Join(", ", lesson.Classes.Select(c => $"{c.Name}(id={c.Id})"))}");
            sb.AppendLine($"JWT: {(string.IsNullOrEmpty(_jwt) ? "❌" : $"✅ ({_jwt.Length} Zeichen)")}");
            sb.AppendLine();

            var classIds = lesson.Classes.Select(c => c.Id).ToHashSet();

            sb.AppendLine("── Exam-Analyse ──");
            var (ok, body, status) = await GetRestAsync($"{_base}/api/rest/view/v1/exams");
            if (!ok) { sb.AppendLine($"  Fehler: {status} {body}"); }
            else
            {
                var exams = (JObject.Parse(body)["exams"] as JArray) ?? new JArray();
                sb.AppendLine($"  Gesamt Exams: {exams.Count}");
                int matchCount = 0;
                var studentMap = new Dictionary<int, string>();
                foreach (var exam in exams)
                {
                    var examClasses = exam["classes"] as JArray;
                    var classNames = examClasses == null ? "?" :
                        string.Join(",", examClasses.Select(c => c is JObject co
                            ? (co["shortName"]?.ToString() ?? co["id"]?.ToString()) : c.ToString()));
                    bool match = examClasses?.Any(c => c is JObject co && classIds.Contains(co["id"]?.Value<int>() ?? 0)) ?? false;
                    if (match)
                    {
                        matchCount++;
                        var students = exam["students"] as JArray;
                        sb.AppendLine($"  ✅ Exam {exam["examId"]} → Klassen: [{classNames}] → {students?.Count ?? 0} Schüler");
                        if (students != null)
                            foreach (var s in students)
                            {
                                var sid = s["id"]?.Value<int>() ?? 0;
                                if (!studentMap.ContainsKey(sid))
                                    studentMap[sid] = s["displayName"]?.ToString() ?? "";
                            }
                    }
                    else
                        sb.AppendLine($"  ❌ Exam {exam["examId"]} → Klassen: [{classNames}]");
                }
                sb.AppendLine($"  → Passende Exams: {matchCount}, eindeutige Schüler: {studentMap.Count}");
                if (studentMap.Count > 0)
                {
                    sb.AppendLine("  Schüler-Vorschau:");
                    foreach (var kv in studentMap.Take(5))
                        sb.AppendLine($"    id={kv.Key} {kv.Value}");
                }
            }

            sb.AppendLine();
            sb.AppendLine("── JSON-RPC Varianten ──");
            foreach (var cls in lesson.Classes)
            {
                var paramVariants = new (string label, object parms)[]
                {
                ("klasseId",  new { klasseId  = cls.Id }),
                ("id+type=1", new { id = cls.Id, type = 1 }),
                ("classId",   new { classId   = cls.Id }),
                };
                foreach (var (label, parms) in paramVariants)
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(4000);
                        var bodyA = JsonConvert.SerializeObject(new { id = "dx", method = "getStudents", @params = parms, jsonrpc = "2.0" });
                        var r = await _http.PostAsync(_rpcUrl, new StringContent(bodyA, Encoding.UTF8, "application/json"), cts.Token);
                        var res = JObject.Parse(await r.Content.ReadAsStringAsync());
                        var err = res["error"]?["message"]?.ToString();
                        var cnt = (res["result"] as JArray)?.Count;
                        sb.AppendLine($"  getStudents({label}): {(err != null ? "❌ " + err : cnt.HasValue ? $"✅ {cnt} Einträge" : "⚠️ kein result")}");
                        if (cnt > 0)
                        {
                            var first = (res["result"] as JArray)![0];
                            sb.AppendLine($"    Felder: {string.Join(", ", ((JObject)first).Properties().Select(p => p.Name))}");
                        }
                    }
                    catch (Exception ex) { sb.AppendLine($"  getStudents({label}): ❌ {ex.Message}"); }
                }
                foreach (var method in new[] { "getClassStudents", "getKlasseStudents" })
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(4000);
                        var bodyB = JsonConvert.SerializeObject(new { id = "dx2", method, @params = new { klasseId = cls.Id }, jsonrpc = "2.0" });
                        var r = await _http.PostAsync(_rpcUrl, new StringContent(bodyB, Encoding.UTF8, "application/json"), cts.Token);
                        var res = JObject.Parse(await r.Content.ReadAsStringAsync());
                        var err = res["error"]?["message"]?.ToString();
                        var cnt = (res["result"] as JArray)?.Count;
                        sb.AppendLine($"  {method}(klasseId): {(err != null ? "❌ " + err : cnt.HasValue ? $"✅ {cnt} Einträge" : "⚠️ kein result")}");
                    }
                    catch (Exception ex) { sb.AppendLine($"  {method}: ❌ {ex.Message}"); }
                }
            }

            sb.AppendLine();
            sb.AppendLine("── classregpage.do Test ──");
            var periodIds = new List<int> { lesson.Id };
            foreach (var pid in await GetPeriodIdsForLessonAsync(lesson))
                if (!periodIds.Contains(pid)) periodIds.Add(pid);
            sb.AppendLine($"  Period-IDs (ttid) gefunden: {(periodIds.Count == 0 ? "keine" : string.Join(", ", periodIds))}");
            foreach (var ttid in periodIds.Take(3))
            {
                var url = $"{_base}/classregpage.do?ttid={ttid}&isBlockSelected=true&request.preventCache={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
                try
                {
                    using var cts = new CancellationTokenSource(8000);
                    var resp2 = await _http.GetAsync(url, cts.Token);
                    var body2 = await resp2.Content.ReadAsStringAsync();
                    var decoded2 = System.Net.WebUtility.HtmlDecode(body2);
                    bool hasStudents = decoded2.Contains("\"students\"");
                    int studentCount = 0;
                    if (hasStudents)
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(decoded2,
                            @"""students""\s*:\s*(\[.*?\])",
                            System.Text.RegularExpressions.RegexOptions.Singleline);
                        if (m.Success) try { studentCount = JArray.Parse(m.Groups[1].Value).Count; } catch { }
                    }
                    sb.AppendLine($"  ttid={ttid}: {(int)resp2.StatusCode} {resp2.StatusCode} hasStudents={hasStudents} count={studentCount}");
                    var previewStart = decoded2.IndexOf("students");
                    var preview2 = previewStart >= 0
                        ? decoded2.Substring(previewStart, Math.Min(300, decoded2.Length - previewStart))
                        : decoded2[..Math.Min(200, decoded2.Length)];
                    sb.AppendLine($"  Preview: {preview2}");
                }
                catch (Exception ex) { sb.AppendLine($"  ttid={ttid}: ❌ {ex.Message}"); }
            }

            sb.AppendLine();
            sb.AppendLine("── Cache-Status ──");
            var cache = LoadCache();
            if (cache == null) sb.AppendLine("  Kein Cache.");
            else foreach (var kl in lesson.Classes)
                sb.AppendLine($"  {kl.Name}: {cache.Students.Count(s => s.ClassIds.Contains(kl.Id))} im Cache");

            return sb.ToString();
        }

        // ── Photo ─────────────────────────────────────────────────────────────
        // Ohne hinterlegtes Foto liefert image.do (useWhiteAvatarDefault=true) eine LEERE Antwort
        // (0 Byte, geprüft 2026-12). Echte Fotos können sehr klein sein (7–9 KB), daher kein
        // Größen-Schwellwert, sondern nur "leer = kein Foto".
        private static bool HasNoPhoto(byte[] bytes) => bytes.Length == 0;

        public async Task<Bitmap?> GetStudentPhotoAsync(int studentId)
        {
            if (studentId <= 0) return null;
            if (_photoCache.TryGetValue(studentId, out var cached)) return cached;

            Bitmap? img = LoadPhotoFromDisk(studentId);
            if (img == null)
            {
                try
                {
                    using var cts = new CancellationTokenSource(5000);
                    var url = $"{_base}/image.do?cat=5&id={studentId}&useWhiteAvatarDefault=true";
                    var req = new HttpRequestMessage(HttpMethod.Get, url);
                    var r = await _http.SendAsync(req, cts.Token);
                    if (r.IsSuccessStatusCode)
                    {
                        var bytes = await r.Content.ReadAsByteArrayAsync();
                        if (!HasNoPhoto(bytes))
                        {
                            img = ToBitmap(bytes);
                            if (img != null) SavePhotoToDisk(studentId, bytes);
                        }
                    }
                }
                catch { }
            }

            _photoCache[studentId] = img;
            return img;
        }

        // rawBytes ist das unveränderte Originalbild vom Server (idR echtes JPEG) - für Zwecke,
        // die eine echte Bilddatei auf Platte brauchen (z.B. SeatingWindow-Fotoordner-Export),
        // statt des auf 120px herunterskalierten img (nur für die schnelle UI-Vorschau gedacht).
        public async Task<(Bitmap? img, byte[]? rawBytes, string detail)> GetStudentPhotoDetailedAsync(int studentId)
        {
            if (studentId <= 0) return (null, null, "Keine gültige ID");
            try
            {
                using var cts = new CancellationTokenSource(6000);
                var url = $"{_base}/image.do?cat=5&id={studentId}&useWhiteAvatarDefault=true";
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                var r = await _http.SendAsync(req, cts.Token);
                if (!r.IsSuccessStatusCode) return (null, null, $"HTTP {(int)r.StatusCode}");
                var ct = r.Content.Headers.ContentType?.MediaType ?? "?";
                var bytes = await r.Content.ReadAsByteArrayAsync();
                if (!ct.StartsWith("image/")) return (null, null, $"Content-Type={ct}");
                if (HasNoPhoto(bytes))
                    return (null, null, "Kein Foto in WebUntis hinterlegt");
                var bmp = ToBitmap(bytes);
                if (bmp == null) return (null, null, "Decode-Fehler");
                SavePhotoToDisk(studentId, bytes);
                _photoCache[studentId] = bmp;
                return (bmp, bytes, $"studentId={studentId}, {bytes.Length / 1024} KB");
            }
            catch (Exception ex) { return (null, null, $"Exception: {ex.Message}"); }
        }

        private static Bitmap? LoadPhotoFromDisk(int studentId)
        {
            try
            {
                var path = Path.Combine(PhotoCacheDir, $"{studentId}.jpg");
                return File.Exists(path) ? ToBitmap(File.ReadAllBytes(path)) : null;
            }
            catch { return null; }
        }

        private static void SavePhotoToDisk(int studentId, byte[] bytes)
        {
            try
            {
                Directory.CreateDirectory(PhotoCacheDir);
                File.WriteAllBytes(Path.Combine(PhotoCacheDir, $"{studentId}.jpg"), bytes);
            }
            catch { }
        }

        public async Task LoadPhotosAsync(List<StudentInfo> students)
        {
            if (students.Count > 60) return;
            var sem = new SemaphoreSlim(4);
            await Task.WhenAll(students.Select(async s => {
                await sem.WaitAsync();
                try { s.Photo = await GetStudentPhotoAsync(s.Id); }
                catch { }
                finally { sem.Release(); }
            }));
        }

        private static Bitmap? ToBitmap(byte[] bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(ms, 120);
            }
            catch { return null; }
        }

        // ── REST helper ───────────────────────────────────────────────────────
        private async Task<(bool ok, string body, HttpStatusCode status)> GetRestAsync(string url, int timeoutMs = 6000)
        {
            try
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrEmpty(_jwt))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _jwt);
                if (!string.IsNullOrEmpty(_tenantId))
                    req.Headers.TryAddWithoutValidation("Tenant-Id", _tenantId);
                var r = await _http.SendAsync(req, cts.Token);
                return (r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync(), r.StatusCode);
            }
            catch (Exception ex) { return (false, ex.Message, HttpStatusCode.RequestTimeout); }
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private void Progress(string msg) => OnProgress?.Invoke(msg);

        private async Task<JObject> RpcAsync(object body)
        {
            var r = await _http.PostAsync(_rpcUrl,
                new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json"));
            r.EnsureSuccessStatusCode();
            var resp = JObject.Parse(await r.Content.ReadAsStringAsync());
            if (resp["error"] == null) _lastRpcOkUtc = DateTime.UtcNow;
            return resp;
        }

        private static int ParseCode(JToken? t)
        {
            if (t == null) return 0;
            if (t.Type == JTokenType.Integer) return t.Value<int>();
            return t.ToString().ToLowerInvariant() switch { "cancelled" => 1, "irregular" => 2, _ => 0 };
        }
    }
}
