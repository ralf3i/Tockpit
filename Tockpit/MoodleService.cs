using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Tockpit
{
    public class MoodleCourse
    {
        public long Id { get; set; }
        public string FullName { get; set; } = "";
        public string ShortName { get; set; } = "";
    }

    public class MoodleAssignment
    {
        public long Id { get; set; }
        public long Cmid { get; set; }
        public long CourseId { get; set; }
        public string CourseName { get; set; } = "";
        public string Name { get; set; } = "";
        public long DueDate { get; set; }
        public long CutoffDate { get; set; }
        public long AllowSubmissionsFromDate { get; set; }
        public long TimeCreated { get; set; }

        public DateTime? DueDateUtc => DueDate > 0
            ? DateTimeOffset.FromUnixTimeSeconds(DueDate).LocalDateTime : null;

        public DateTime? AssignedDate
        {
            get
            {
                if (AllowSubmissionsFromDate > 0)
                    return DateTimeOffset.FromUnixTimeSeconds(AllowSubmissionsFromDate).LocalDateTime;
                if (TimeCreated > 0)
                    return DateTimeOffset.FromUnixTimeSeconds(TimeCreated).LocalDateTime;
                // Fallback: 4 Wochen vor der Frist — Aufgabe wurde vermutlich irgendwann davor gestellt
                if (DueDate > 0)
                    return DateTimeOffset.FromUnixTimeSeconds(DueDate).LocalDateTime.AddDays(-28);
                return null;
            }
        }

        public string AssignUrl(string baseUrl) =>
            $"{baseUrl.TrimEnd('/')}/mod/assign/view.php?id={Cmid}";
    }

    public class MoodleSubmissionFile
    {
        public string FileName { get; set; } = "";
        public string FileUrl { get; set; } = "";
        public long FileSize { get; set; }
    }

    public class MoodleSubmission
    {
        public long Id { get; set; }
        public long UserId { get; set; }
        public string Status { get; set; } = ""; // "new", "draft", "submitted"
        public long TimeModified { get; set; }    // Unix timestamp
        public List<MoodleSubmissionFile> Files { get; set; } = new();
        public string? OnlineText { get; set; }   // Inhalt einer "Online-Text"-Abgabe (kein Datei-Upload)

        public DateTime? SubmittedAt => TimeModified > 0
            ? DateTimeOffset.FromUnixTimeSeconds(TimeModified).LocalDateTime : null;
    }

    public class MoodleQuiz
    {
        public long Id { get; set; }
        public long Cmid { get; set; }
        public long CourseId { get; set; }
        public string Name { get; set; } = "";
    }

    public class MoodleQuizAttempt
    {
        public long Id { get; set; }
        public long UserId { get; set; }
        public string State { get; set; } = ""; // "inprogress", "finished", "abandoned", ...
        public long TimeFinish { get; set; }
        public double? SumGrades { get; set; }

        public DateTime? FinishedAt => TimeFinish > 0
            ? DateTimeOffset.FromUnixTimeSeconds(TimeFinish).LocalDateTime : null;
    }

    // Eine Frage+Antwort eines Testversuchs, Antworttext bereits aus dem von Moodle
    // gelieferten HTML extrahiert (siehe MoodleService.ExtractAnswerText). QuestionText/Options/
    // MaxMark sind je Slot bei jedem Schüler identisch (dieselbe Frage, dieselbe Höchstpunktzahl)
    // — werden in GetQuizAnswersAsync einmal pro Slot zu MoodleQuizQuestion dedupliziert, damit
    // sie nicht pro Schüler wiederholt im Export landen. Nur Mark (die tatsächlich erreichte
    // Punktzahl) ist wirklich pro Schüler unterschiedlich und bleibt hier.
    public class MoodleQuizAnswer
    {
        public int Slot { get; set; }
        public string Number { get; set; } = "";
        public string QuestionText { get; set; } = "";
        // Bei Multiple-/Single-Choice-Fragen alle angebotenen Optionen (gleich für jeden Schüler,
        // siehe QuestionText); bei Freitext-/Essay-Fragen leer.
        public List<string> Options { get; set; } = new();
        public string Text { get; set; } = "";
        public double? Mark { get; set; }
        public double? MaxMark { get; set; }
    }

    // Eine Frage, einmal pro Test (nicht pro Schüler): Text, Antwortmöglichkeiten und die
    // Höchstpunktzahl ("Erreichbare Punkte", in Moodles eigener Testverwaltung "Höchste
    // Bewertung" genannt — gleiche Zahl, aus derselben mod_quiz_get_attempt_review-Antwort
    // (`maxmark`) wie schon zuvor, nur hier dedupliziert statt pro Schüler wiederholt).
    public class MoodleQuizQuestion
    {
        public int Slot { get; set; }
        public string Number { get; set; } = "";
        public string Text { get; set; } = "";
        public List<string> Options { get; set; } = new();
        public double? MaxMark { get; set; }
    }

    public class MoodleUser
    {
        public long Id { get; set; }
        public string FullName { get; set; } = "";
        public string FirstName { get; set; } = "";
        public string LastName  { get; set; } = "";
        public string Email { get; set; } = "";
        public string UserName { get; set; } = "";

        // Variante "Vorname Nachname" für Vergleich mit WebUntis (foreName + longName)
        public string FullNameForwardOrder  => $"{FirstName} {LastName}".Trim();
        // Variante "Nachname Vorname" falls Moodle so konfiguriert ist
        public string FullNameReverseOrder  => $"{LastName} {FirstName}".Trim();
    }

    public class MoodleGrade
    {
        public long UserId { get; set; }
        public double? Grade { get; set; }   // null = nicht bewertet
        public long TimeModified { get; set; }
    }

    public enum SubmissionStatus { Missing, Draft, OnTime, Late }

    public class MoodleSubmissionRow
    {
        public MoodleUser User { get; set; } = new();
        public MoodleSubmission? Submission { get; set; }
        public SubmissionStatus Status { get; set; }
        public MoodleGrade? Grade { get; set; }

        public string StatusLabel => Status switch
        {
            SubmissionStatus.OnTime => "Pünktlich",
            SubmissionStatus.Late   => "Verspätet",
            SubmissionStatus.Draft  => "Entwurf",
            _                       => "Fehlend"
        };
        public string StatusIcon => Status switch
        {
            SubmissionStatus.OnTime => "✓",
            SubmissionStatus.Late   => "⚠",
            SubmissionStatus.Draft  => "✎",
            _                       => "✗"
        };
        public string SubmittedAtStr => Submission?.SubmittedAt?.ToString("dd.MM.yyyy HH:mm") ?? "–";

        public string GradeStr
        {
            get
            {
                var g = Grade?.Grade;
                if (!g.HasValue) return "";
                return g.Value == Math.Floor(g.Value)
                    ? ((int)g.Value).ToString()
                    : g.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        public bool? IsPresent { get; set; }

        public string IsPresentStr => IsPresent switch
        {
            true  => "✓",
            false => "✗",
            null  => "–"
        };
    }

    // cached state for startup-check
    public class MoodleCache
    {
        public DateTime CheckedAt { get; set; }
        public List<MoodleCachedAssignment> Assignments { get; set; } = new();
    }

    public class MoodleCachedSubmission
    {
        public long UserId { get; set; }
        public string Status { get; set; } = "";
        public long TimeModified { get; set; }
        public double? GradeValue { get; set; }   // null = nicht getrackt / nicht bewertet
    }

    public class MoodleCachedAssignment
    {
        public long AssignmentId { get; set; }
        public string AssignmentName { get; set; } = "";
        public List<long> SubmittedUserIds { get; set; } = new();
        public List<MoodleCachedSubmission> Submissions { get; set; } = new();
    }

    public class MoodleService
    {
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private string _baseUrl = "";
        private string _token = "";
        private string _privateToken = "";
        private long   _userId = 0;

        private static readonly string CachePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Tockpit", "moodle_cache.json");

        public bool IsLoggedIn => !string.IsNullOrEmpty(_token);

        public async Task LoginAsync(string moodleUrl, string username, string password)
        {
            _baseUrl = moodleUrl.TrimEnd('/');
            var url = $"{_baseUrl}/login/token.php";
            var form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string,string>("username", username),
                new KeyValuePair<string,string>("password", password),
                new KeyValuePair<string,string>("service",  "moodle_mobile_app")
            });
            var resp = await _http.PostAsync(url, form);
            var body = await resp.Content.ReadAsStringAsync();
            var json = JObject.Parse(body);

            if (json["error"] != null)
                throw new Exception($"Moodle-Login: {json["error"]}");
            _token        = json["token"]?.ToString()
                ?? throw new Exception("Kein Token in Moodle-Antwort.");
            _privateToken = json["privatetoken"]?.ToString() ?? "";
        }

        private async Task<JToken> CallAsync(string function, Dictionary<string, string>? extra = null)
        {
            var url = $"{_baseUrl}/webservice/rest/server.php";
            var parms = new Dictionary<string, string>
            {
                ["wstoken"]           = _token,
                ["wsfunction"]        = function,
                ["moodlewsrestformat"] = "json"
            };
            if (extra != null)
                foreach (var kv in extra) parms[kv.Key] = kv.Value;

            var resp = await _http.PostAsync(url, new FormUrlEncodedContent(parms));
            var body = await resp.Content.ReadAsStringAsync();
            var tok = JToken.Parse(body);

            // Moodle liefert {"exception":...} bei Fehlern
            if (tok is JObject obj && obj["exception"] != null)
                throw new Exception($"Moodle API: {obj["message"] ?? obj["exception"]}");
            return tok;
        }

        // Öffnet die Ziel-URL eingeloggt im Browser — fällt auf direkte URL zurück wenn nicht verfügbar
        public async Task<string> GetAutoLoginUrlAsync(string targetUrl)
        {
            if (string.IsNullOrEmpty(_privateToken) || _userId == 0)
                return targetUrl;
            try
            {
                var result = await CallAsync("tool_mobile_get_autologin_key",
                    new() { ["privatetoken"] = _privateToken });
                var key = result["key"]?.ToString();
                if (string.IsNullOrEmpty(key)) return targetUrl;
                var encoded = Uri.EscapeDataString(targetUrl);
                return $"{_baseUrl}/admin/tool/mobile/autologin.php" +
                       $"?userid={_userId}&key={key}&urltogo={encoded}";
            }
            catch { return targetUrl; }
        }

        public async Task<List<MoodleCourse>> GetMyCoursesAsync()
        {
            var info = await CallAsync("core_webservice_get_site_info");
            var userId = info["userid"]?.Value<long>() ?? 0;
            if (_userId == 0) _userId = userId;

            var courses = await CallAsync("core_enrol_get_users_courses",
                new() { ["userid"] = userId.ToString() });

            var result = new List<MoodleCourse>();
            if (courses is JArray arr)
                foreach (var c in arr)
                    result.Add(new MoodleCourse
                    {
                        Id        = c["id"]?.Value<long>() ?? 0,
                        FullName  = c["fullname"]?.ToString() ?? "",
                        ShortName = c["shortname"]?.ToString() ?? ""
                    });
            return result;
        }

        public async Task<List<MoodleAssignment>> GetAssignmentsAsync(long courseId)
        {
            var raw = await CallAsync("mod_assign_get_assignments",
                new() { ["courseids[0]"] = courseId.ToString() });

            var result = new List<MoodleAssignment>();
            var courses = raw["courses"] as JArray;
            if (courses == null) return result;

            foreach (var course in courses)
            {
                var assigns = course["assignments"] as JArray;
                if (assigns == null) continue;
                var courseName = course["fullname"]?.ToString() ?? "";
                foreach (var a in assigns)
                    result.Add(new MoodleAssignment
                    {
                        Id         = a["id"]?.Value<long>() ?? 0,
                        Cmid       = a["cmid"]?.Value<long>() ?? 0,
                        CourseId   = courseId,
                        CourseName = courseName,
                        Name       = a["name"]?.ToString() ?? "",
                        DueDate                  = a["duedate"]?.Value<long>() ?? 0,
                        CutoffDate               = a["cutoffdate"]?.Value<long>() ?? 0,
                        AllowSubmissionsFromDate = a["allowsubmissionsfromdate"]?.Value<long>() ?? 0,
                        TimeCreated              = a["timecreated"]?.Value<long>() ?? 0
                    });
            }
            return result;
        }

        public async Task<List<MoodleSubmission>> GetSubmissionsAsync(long assignmentId)
        {
            var raw = await CallAsync("mod_assign_get_submissions",
                new() { ["assignmentids[0]"] = assignmentId.ToString() });

            var result = new List<MoodleSubmission>();
            var assigns = raw["assignments"] as JArray;
            if (assigns == null) return result;

            foreach (var a in assigns)
            {
                var subs = a["submissions"] as JArray;
                if (subs == null) continue;
                foreach (var s in subs)
                {
                    var sub = new MoodleSubmission
                    {
                        Id           = s["id"]?.Value<long>() ?? 0,
                        UserId       = s["userid"]?.Value<long>() ?? 0,
                        Status       = s["status"]?.ToString() ?? "new",
                        TimeModified = s["timemodified"]?.Value<long>() ?? 0
                    };

                    var plugins = s["plugins"] as JArray;
                    if (plugins != null)
                        foreach (var plugin in plugins)
                        {
                            var fileAreas = plugin["fileareas"] as JArray;
                            if (fileAreas != null)
                                foreach (var area in fileAreas)
                                {
                                    var files = area["files"] as JArray;
                                    if (files == null) continue;
                                    foreach (var f in files)
                                    {
                                        var url = f["fileurl"]?.ToString();
                                        if (string.IsNullOrEmpty(url)) continue;
                                        sub.Files.Add(new MoodleSubmissionFile
                                        {
                                            FileName = f["filename"]?.ToString() ?? "datei",
                                            FileUrl  = url,
                                            FileSize = f["filesize"]?.Value<long>() ?? 0
                                        });
                                    }
                                }

                            var editorFields = plugin["editorfields"] as JArray;
                            if (editorFields != null)
                            {
                                var text = editorFields
                                    .Select(ef => ef["text"]?.ToString())
                                    .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
                                if (!string.IsNullOrWhiteSpace(text))
                                    sub.OnlineText = text;
                            }
                        }

                    result.Add(sub);
                }
            }
            return result;
        }

        public async Task<List<MoodleUser>> GetEnrolledUsersAsync(long courseId)
        {
            var raw = await CallAsync("core_enrol_get_enrolled_users",
                new() { ["courseid"] = courseId.ToString() });

            var result = new List<MoodleUser>();
            if (raw is JArray arr)
                foreach (var u in arr)
                {
                    // nur Teilnehmer, deren Rolle ausschließlich "Student:in" (shortname "student") ist —
                    // Kombinationen wie Student + Lehrer/Manager werden ausgeschlossen
                    var roles = u["roles"] as JArray;
                    bool isStudent = roles != null && roles.Count > 0 && roles.All(r =>
                        string.Equals(r["shortname"]?.ToString(), "student", StringComparison.OrdinalIgnoreCase) ||
                        (r["name"]?.ToString() ?? "").StartsWith("Student", StringComparison.OrdinalIgnoreCase));
                    if (!isStudent) continue;
                    result.Add(new MoodleUser
                    {
                        Id        = u["id"]?.Value<long>() ?? 0,
                        FullName  = u["fullname"]?.ToString() ?? "",
                        FirstName = u["firstname"]?.ToString() ?? "",
                        LastName  = u["lastname"]?.ToString() ?? "",
                        Email     = u["email"]?.ToString() ?? "",
                        UserName  = u["username"]?.ToString() ?? ""
                    });
                }
            return result;
        }

        // ── Tests (Quizzes) ─────────────────────────────────────────────────────
        // Nutzt dieselben moodle_mobile_app-Webservice-Funktionen wie die Moodle-App
        // (mod_quiz_get_quizzes_by_courses / mod_quiz_get_user_attempts / mod_quiz_get_attempt_review),
        // also denselben Token wie für die Aufgaben-Funktionen oben — keine zusätzliche
        // Freischaltung auf Admin-Seite nötig, sofern der Lehrer-Account die übliche
        // mod/quiz:viewreports-Berechtigung hat (Standard für die Lehrer-Rolle).
        // Nicht gegen diese konkrete Instanz per HAR verifiziert — bei Fehlern (z.B.
        // "Zugriff verweigert") bitte die genaue Moodle-Fehlermeldung mitschicken.

        public async Task<List<MoodleQuiz>> GetQuizzesAsync(long courseId)
        {
            var raw = await CallAsync("mod_quiz_get_quizzes_by_courses",
                new() { ["courseids[0]"] = courseId.ToString() });

            var result = new List<MoodleQuiz>();
            var quizzes = raw["quizzes"] as JArray;
            if (quizzes == null) return result;
            foreach (var q in quizzes)
                result.Add(new MoodleQuiz
                {
                    Id       = q["id"]?.Value<long>() ?? 0,
                    Cmid     = q["coursemodule"]?.Value<long>() ?? 0,
                    CourseId = courseId,
                    Name     = q["name"]?.ToString() ?? ""
                });
            return result;
        }

        public async Task<List<MoodleQuizAttempt>> GetQuizAttemptsAsync(long quizId, long userId)
        {
            var raw = await CallAsync("mod_quiz_get_user_attempts", new()
            {
                ["quizid"]          = quizId.ToString(),
                ["userid"]          = userId.ToString(),
                ["status"]          = "all",
                ["includepreviews"] = "0"
            });

            var result = new List<MoodleQuizAttempt>();
            var attempts = raw["attempts"] as JArray;
            if (attempts == null) return result;
            foreach (var a in attempts)
                result.Add(new MoodleQuizAttempt
                {
                    Id         = a["id"]?.Value<long>() ?? 0,
                    UserId     = a["userid"]?.Value<long>() ?? 0,
                    State      = a["state"]?.ToString() ?? "",
                    TimeFinish = a["timefinish"]?.Value<long>() ?? 0,
                    SumGrades  = ParseNullableDouble(a["sumgrades"])
                });
            return result;
        }

        public async Task<List<MoodleQuizAnswer>> GetQuizAttemptReviewAsync(long attemptId)
        {
            var raw = await CallAsync("mod_quiz_get_attempt_review", new()
            {
                ["attemptid"] = attemptId.ToString(),
                ["page"]      = "-1"
            });

            var result = new List<MoodleQuizAnswer>();
            var questions = raw["questions"] as JArray;
            if (questions == null) return result;
            foreach (var q in questions)
            {
                var html = q["html"]?.ToString() ?? "";
                result.Add(new MoodleQuizAnswer
                {
                    Slot         = q["slot"]?.Value<int>() ?? 0,
                    Number       = q["number"]?.ToString() ?? "",
                    QuestionText = ExtractQuestionText(html),
                    Options      = ExtractOptions(html),
                    Text         = ExtractAnswerText(html),
                    Mark         = ParseNullableDouble(q["mark"]),
                    MaxMark      = ParseNullableDouble(q["maxmark"])
                });
            }
            return result;
        }

        // Lädt für jeden übergebenen Schüler den letzten abgeschlossenen Versuch + dessen
        // Antworten, sowie einmal pro Slot den Frage-Text (aus dem ersten Versuch, der ihn liefert —
        // identisch für alle Schüler, daher nicht pro Schüler wiederholt). Schüler ohne
        // abgeschlossenen Versuch bekommen eine leere Antwortliste.
        public async Task<(List<MoodleQuizQuestion> Questions,
            List<(MoodleUser User, MoodleQuizAttempt? Attempt, List<MoodleQuizAnswer> Answers)> Students)>
            GetQuizAnswersAsync(MoodleQuiz quiz, List<MoodleUser> users, IProgress<string>? progress = null)
        {
            var result = new List<(MoodleUser, MoodleQuizAttempt?, List<MoodleQuizAnswer>)>();
            foreach (var user in users.OrderBy(u => u.LastName).ThenBy(u => u.FirstName))
            {
                progress?.Report($"Lade: {user.FullName} …");
                var attempts = await GetQuizAttemptsAsync(quiz.Id, user.Id);
                var best = attempts
                    .Where(a => a.State == "finished")
                    .OrderByDescending(a => a.TimeFinish)
                    .FirstOrDefault();
                if (best == null)
                {
                    result.Add((user, null, new List<MoodleQuizAnswer>()));
                    continue;
                }
                var answers = await GetQuizAttemptReviewAsync(best.Id);
                result.Add((user, best, answers));
            }

            var questions = result
                .SelectMany(r => r.Item3)
                .GroupBy(a => a.Slot)
                .OrderBy(g => g.Key)
                .Select(g => new MoodleQuizQuestion
                {
                    Slot    = g.Key,
                    Number  = g.First().Number,
                    Text    = g.Select(a => a.QuestionText).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? "",
                    Options = g.Select(a => a.Options).FirstOrDefault(o => o.Count > 0) ?? new List<string>(),
                    MaxMark = g.Select(a => a.MaxMark).FirstOrDefault(m => m.HasValue)
                })
                .ToList();

            return (questions, result);
        }

        // mark/maxmark/sumgrades kommen von mod_quiz_get_attempt_review teils als String mit
        // Komma als Dezimaltrennzeichen (z.B. "1,00", "0,75" — deutsches Zahlenformat, nicht
        // Invariant Culture wie sonst bei dieser API üblich), daher Komma→Punkt vor dem Parsen.
        private static double? ParseNullableDouble(JToken? token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            var s = token.ToString().Replace(",", ".");
            if (string.IsNullOrWhiteSpace(s)) return null;
            return double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
        }

        // Extrahiert den reinen Antworttext aus dem von mod_quiz_get_attempt_review gelieferten
        // Frage-HTML: bevorzugt den Inhalt eines <textarea> (Freitext/Essay, erhält Zeilenumbrüche),
        // sonst den Inhalt von <div class="answer"> mit grob entfernten Tags (Multiple-Choice etc.).
        private static string ExtractAnswerText(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";

            var taMatch = System.Text.RegularExpressions.Regex.Match(html,
                @"<textarea[^>]*>(.*?)</textarea>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            if (taMatch.Success)
            {
                var decoded = System.Net.WebUtility.HtmlDecode(taMatch.Groups[1].Value).Trim();
                return decoded.Replace("\r\n", "\n");
            }

            // Multiple-/Single-Choice (qtype_multichoice): jede Option steckt in einem eigenen
            // <div class="r0"|"r1">, das ausgewählte hat "checked" am <input> — nur dessen Text
            // als Antwort nehmen, nicht alle Optionen durcheinander (siehe ExtractOptions für die
            // volle Optionsliste). Struktur anhand echten HTML-Exports verifiziert, siehe CLAUDE.md.
            var choiceMatches = System.Text.RegularExpressions.Regex.Matches(html,
                @"<div class=""r[01][^""]*""[^>]*>(?<input><input[^>]*>).*?<div class=""flex-fill ms-1"">(?<text>.*?)</div>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            if (choiceMatches.Count > 0)
            {
                foreach (System.Text.RegularExpressions.Match m in choiceMatches)
                {
                    if (!m.Groups["input"].Value.Contains("checked")) continue;
                    var optText = System.Text.RegularExpressions.Regex.Replace(m.Groups["text"].Value, "<[^>]+>", "");
                    return System.Net.WebUtility.HtmlDecode(optText).Trim();
                }
                return ""; // keine Option ausgewählt
            }

            // Zuordnungsfrage (qtype_match): eine Tabelle, je Zeile <tr class="r0"|"r1"> mit dem
            // linken Begriff (<td class="text">) und einem <select> rechts; die Dropdown-Optionen
            // sind in jeder Zeile dieselbe Auswahl-Liste (siehe ExtractOptions). Platzhalter
            // "Auswählen ..." hat immer value="0" und zählt nicht als Zuordnung. Struktur anhand
            // echten HTML-Exports verifiziert, siehe CLAUDE.md.
            var matchRows = GetMatchRows(html);
            if (matchRows.Count > 0)
            {
                var pairs = matchRows.Select(r =>
                    $"{r.Item} → {(string.IsNullOrEmpty(r.Chosen) ? "(nicht zugeordnet)" : r.Chosen)}");
                return string.Join("\n", pairs);
            }

            // Generischer Fallback für andere Fragetypen: ganzer Antwortbereich, Tags grob entfernt
            var divMatch = System.Text.RegularExpressions.Regex.Match(html,
                @"<div class=""answer"">(.*?)</div>\s*</div>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            var inner = divMatch.Success ? divMatch.Groups[1].Value : html;
            inner = System.Text.RegularExpressions.Regex.Replace(inner, @"<br\s*/?>", "\n");
            inner = System.Text.RegularExpressions.Regex.Replace(inner, "<[^>]+>", "");
            var decodedFallback = System.Net.WebUtility.HtmlDecode(inner).Trim();
            return decodedFallback.Replace("\r\n", "\n");
        }

        // Liefert alle angebotenen Optionen einer Multiple-/Single-Choice- ODER Zuordnungsfrage
        // (gleiche Strukturen wie in ExtractAnswerText beschrieben), unabhängig davon was/ob
        // ausgewählt wurde. Leere Liste bei anderen Fragetypen (z.B. Freitext/Essay).
        private static List<string> ExtractOptions(string html)
        {
            var options = new List<string>();
            if (string.IsNullOrEmpty(html)) return options;

            var matches = System.Text.RegularExpressions.Regex.Matches(html,
                @"<div class=""r[01][^""]*""[^>]*>.*?<div class=""flex-fill ms-1"">(.*?)</div>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            foreach (System.Text.RegularExpressions.Match m in matches)
            {
                var text = System.Text.RegularExpressions.Regex.Replace(m.Groups[1].Value, "<[^>]+>", "");
                text = System.Net.WebUtility.HtmlDecode(text).Trim();
                if (!string.IsNullOrWhiteSpace(text)) options.Add(text);
            }
            if (options.Count > 0) return options;

            // Zuordnungsfrage: die Dropdown-Optionen sind in jeder Zeile identisch — einmal
            // einsammeln (dedupliziert), Platzhalter "Auswählen ..." (value="0") ausgeschlossen.
            var matchRows = GetMatchRows(html);
            var seen = new HashSet<string>();
            foreach (var row in matchRows)
                foreach (var label in row.AllOptions)
                    if (seen.Add(label)) options.Add(label);
            return options;
        }

        // Parst eine Zuordnungsfrage (qtype_match) in ihre Zeilen: linker Begriff, aktuell
        // gewählte Beschreibung (leer wenn noch auf dem Platzhalter "Auswählen ..." steht) und
        // die vollständige Options-Liste dieser Zeile (für alle Zeilen identisch).
        private static List<(string Item, string Chosen, List<string> AllOptions)> GetMatchRows(string html)
        {
            var result = new List<(string Item, string Chosen, List<string> AllOptions)>();
            var rowMatches = System.Text.RegularExpressions.Regex.Matches(html,
                @"<tr class=""r[01][^""]*""[^>]*>(.*?)</tr>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            if (rowMatches.Count == 0 || !html.Contains("<select")) return result;

            foreach (System.Text.RegularExpressions.Match row in rowMatches)
            {
                var rowHtml = row.Groups[1].Value;
                var itemMatch = System.Text.RegularExpressions.Regex.Match(rowHtml,
                    @"<td class=""text""[^>]*>(.*?)</td>", System.Text.RegularExpressions.RegexOptions.Singleline);
                if (!itemMatch.Success) continue;
                var item = System.Net.WebUtility.HtmlDecode(
                    System.Text.RegularExpressions.Regex.Replace(itemMatch.Groups[1].Value, "<[^>]+>", "")).Trim();

                string chosen = "";
                var rowOptions = new List<string>();
                foreach (System.Text.RegularExpressions.Match opt in System.Text.RegularExpressions.Regex.Matches(
                    rowHtml, @"<option(?<attrs>[^>]*)>(?<label>.*?)</option>",
                    System.Text.RegularExpressions.RegexOptions.Singleline))
                {
                    var attrs = opt.Groups["attrs"].Value;
                    var valMatch = System.Text.RegularExpressions.Regex.Match(attrs, @"value=""([^""]*)""");
                    var isPlaceholder = valMatch.Success && valMatch.Groups[1].Value == "0";
                    var label = System.Net.WebUtility.HtmlDecode(
                        System.Text.RegularExpressions.Regex.Replace(opt.Groups["label"].Value, "<[^>]+>", "")).Trim();

                    if (!isPlaceholder && !string.IsNullOrWhiteSpace(label))
                        rowOptions.Add(label);
                    if (attrs.Contains("selected") && !isPlaceholder)
                        chosen = label;
                }
                result.Add((item, chosen, rowOptions));
            }
            return result;
        }

        // Extrahiert den reinen Fragetext aus demselben Frage-HTML wie ExtractAnswerText
        // (Inhalt von <div class="qtext">). Bilder (z.B. ein eingebettetes ER-Diagramm) können
        // nicht als Text mit, werden aber als "[Bild: <URL>]"-Platzhalter erhalten statt stillschweigend
        // verworfen. Regexbasiert wie ExtractAnswerText — bei Fragen mit ungewöhnlich verschachteltem
        // HTML (Tabellen o.ä.) ggf. unvollständig.
        private static string ExtractQuestionText(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";

            var match = System.Text.RegularExpressions.Regex.Match(html,
                @"<div class=""qtext""[^>]*>(.*?)</div>\s*</div>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            if (!match.Success) return "";

            var inner = match.Groups[1].Value;
            inner = System.Text.RegularExpressions.Regex.Replace(inner,
                @"<img[^>]*\ssrc=""([^""]+)""[^>]*/?>", "[Bild: $1]");
            inner = System.Text.RegularExpressions.Regex.Replace(inner, @"<br\s*/?>", "\n");
            inner = System.Text.RegularExpressions.Regex.Replace(inner, "</p>", "\n\n");
            inner = System.Text.RegularExpressions.Regex.Replace(inner, "<[^>]+>", "");

            var decoded = System.Net.WebUtility.HtmlDecode(inner).Trim().Replace("\r\n", "\n");
            return System.Text.RegularExpressions.Regex.Replace(decoded, "\n{3,}", "\n\n");
        }

        // Kombiniert Teilnehmer + Abgaben + Bewertungen zu fertigen Zeilen
        public async Task<List<MoodleSubmissionRow>> GetSubmissionRowsAsync(
            MoodleAssignment assignment, List<MoodleUser> users)
        {
            var submissions = await GetSubmissionsAsync(assignment.Id);
            var grades      = await GetGradesAsync(assignment.Id);
            var subMap      = submissions.ToDictionary(s => s.UserId);

            var rows = new List<MoodleSubmissionRow>();
            foreach (var user in users.OrderBy(u => u.FullName))
            {
                subMap.TryGetValue(user.Id, out var sub);
                grades.TryGetValue(user.Id, out var grade);
                var status = DetermineStatus(assignment, sub);
                rows.Add(new MoodleSubmissionRow { User = user, Submission = sub, Status = status, Grade = grade });
            }
            return rows;
        }

        public async Task<Dictionary<long, MoodleGrade>> GetGradesAsync(long assignmentId)
        {
            var result = new Dictionary<long, MoodleGrade>();
            try
            {
                var raw     = await CallAsync("mod_assign_get_grades",
                    new() { ["assignmentids[0]"] = assignmentId.ToString() });
                var assigns = raw["assignments"] as JArray;
                if (assigns == null) return result;

                foreach (var a in assigns)
                {
                    var grades = a["grades"] as JArray;
                    if (grades == null) continue;
                    foreach (var g in grades)
                    {
                        var userId   = g["userid"]?.Value<long>() ?? 0;
                        var gradeStr = g["grade"]?.ToString() ?? "-1";
                        double? gradeVal = null;
                        if (double.TryParse(gradeStr, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0)
                            gradeVal = d;
                        result[userId] = new MoodleGrade
                        {
                            UserId       = userId,
                            Grade        = gradeVal,
                            TimeModified = g["timemodified"]?.Value<long>() ?? 0
                        };
                    }
                }
            }
            catch { }
            return result;
        }

        private static SubmissionStatus DetermineStatus(MoodleAssignment assignment, MoodleSubmission? sub)
        {
            if (sub == null || sub.Status == "new") return SubmissionStatus.Missing;
            if (sub.Status == "draft") return SubmissionStatus.Draft;
            // submitted
            if (assignment.DueDate <= 0) return SubmissionStatus.OnTime;
            return sub.TimeModified <= assignment.DueDate
                ? SubmissionStatus.OnTime
                : SubmissionStatus.Late;
        }

        // Lädt alle Abgabedateien (+ Online-Text als .html) einer Aufgabe herunter,
        // sortiert in einen Unterordner pro Schüler. Gibt die Anzahl geschriebener Dateien zurück.
        public async Task<int> DownloadSubmissionFilesAsync(
            List<MoodleSubmissionRow> rows, string destFolder, IProgress<string>? progress = null)
        {
            int written = 0;
            foreach (var row in rows)
            {
                var sub = row.Submission;
                if (sub == null || (sub.Files.Count == 0 && string.IsNullOrWhiteSpace(sub.OnlineText)))
                    continue;

                var studentDir = Path.Combine(destFolder, SanitizeForPath(row.User.FullName));
                Directory.CreateDirectory(studentDir);

                foreach (var file in sub.Files)
                {
                    progress?.Report($"Lade herunter: {row.User.FullName} – {file.FileName}");
                    try
                    {
                        var sep = file.FileUrl.Contains('?') ? "&" : "?";
                        var url = $"{file.FileUrl}{sep}token={_token}";
                        var bytes = await _http.GetByteArrayAsync(url);
                        var destPath = Path.Combine(studentDir, SanitizeForPath(file.FileName));
                        await File.WriteAllBytesAsync(destPath, bytes);
                        written++;
                    }
                    catch { /* einzelne Datei übersprungen, Rest läuft weiter */ }
                }

                if (sub.Files.Count == 0 && !string.IsNullOrWhiteSpace(sub.OnlineText))
                {
                    var destPath = Path.Combine(studentDir, "Abgabetext.html");
                    await File.WriteAllTextAsync(destPath, sub.OnlineText);
                    written++;
                }
            }
            return written;
        }

        private static string SanitizeForPath(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim();
        }

        // ── Cache für Startup-Check ─────────────────────────────────────────────

        public MoodleCache LoadCache()
        {
            try
            {
                if (File.Exists(CachePath))
                    return JsonSerializer.Deserialize<MoodleCache>(File.ReadAllText(CachePath)) ?? new();
            }
            catch { }
            return new();
        }

        public void SaveCache(MoodleCache cache)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                File.WriteAllText(CachePath, JsonSerializer.Serialize(cache,
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        // Liefert den letzten bekannten Stand für (assignmentId, userId) aus dem Cache
        public (string status, long timeModified, double? gradeValue)? GetCachedSubmission(
            MoodleCache cache, long assignmentId, long userId)
        {
            var ca = cache.Assignments.FirstOrDefault(a => a.AssignmentId == assignmentId);
            if (ca == null) return null;
            var cs = ca.Submissions.FirstOrDefault(s => s.UserId == userId);
            if (cs == null) return null;
            return (cs.Status, cs.TimeModified, cs.GradeValue);
        }

        // Aktualisiert den Cache nach einem Export
        public void UpdateCacheFromExport(
            List<(MoodleAssignment Assignment, List<MoodleSubmissionRow> Rows)> allData)
        {
            var cache = LoadCache();
            foreach (var (assign, rows) in allData)
            {
                var ca = cache.Assignments.FirstOrDefault(a => a.AssignmentId == assign.Id);
                if (ca == null)
                {
                    ca = new MoodleCachedAssignment { AssignmentId = assign.Id, AssignmentName = assign.Name };
                    cache.Assignments.Add(ca);
                }
                ca.AssignmentName = assign.Name;
                ca.Submissions = rows.Select(r => new MoodleCachedSubmission
                {
                    UserId       = r.User.Id,
                    Status       = r.Submission?.Status ?? "new",
                    TimeModified = r.Submission?.TimeModified ?? 0,
                    GradeValue   = r.Grade?.Grade
                }).ToList();
                ca.SubmittedUserIds = rows
                    .Where(r => r.Status is SubmissionStatus.OnTime or SubmissionStatus.Late)
                    .Select(r => r.User.Id).ToList();
            }
            cache.CheckedAt = DateTime.Now;
            SaveCache(cache);
        }

        // Gibt neue Abgaben seit letztem Cache zurück: (AssignmentName, UserFullName)
        public async Task<List<(string Assignment, string User)>> CheckNewSubmissionsAsync(
            List<MoodleAssignment> assignments, List<MoodleUser> allUsers)
        {
            var cache = LoadCache();
            var cacheMap = cache.Assignments.ToDictionary(a => a.AssignmentId);
            var userMap = allUsers.ToDictionary(u => u.Id);
            var newItems = new List<(string, string)>();

            foreach (var assignment in assignments)
            {
                var subs = await GetSubmissionsAsync(assignment.Id);
                var submittedIds = subs
                    .Where(s => s.Status == "submitted")
                    .Select(s => s.UserId)
                    .ToHashSet();

                var knownIds = cacheMap.TryGetValue(assignment.Id, out var ca)
                    ? ca.SubmittedUserIds.ToHashSet()
                    : new HashSet<long>();

                foreach (var uid in submittedIds.Except(knownIds))
                {
                    var name = userMap.TryGetValue(uid, out var u) ? u.FullName : $"ID {uid}";
                    newItems.Add((assignment.Name, name));
                }
            }

            // Cache aktualisieren
            var newCache = new MoodleCache
            {
                CheckedAt = DateTime.Now,
                Assignments = assignments.Select(a => new MoodleCachedAssignment
                {
                    AssignmentId   = a.Id,
                    AssignmentName = a.Name,
                    SubmittedUserIds = new List<long>()
                }).ToList()
            };
            // Alle aktuellen Submissions in neuen Cache schreiben
            foreach (var ca2 in newCache.Assignments)
            {
                var subs = await GetSubmissionsAsync(ca2.AssignmentId);
                ca2.SubmittedUserIds = subs
                    .Where(s => s.Status == "submitted")
                    .Select(s => s.UserId)
                    .ToList();
            }
            SaveCache(newCache);

            return newItems;
        }
    }
}
