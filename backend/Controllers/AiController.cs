using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using backend.Data;
using backend.Models;
using backend.DTOs;
using backend.Services;

namespace backend.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [EnableRateLimiting("ai")]
    public class AiController : ControllerBase
    {
        private readonly RecruitmentDbContext _context;
        private readonly IGeminiService _geminiService;
        private readonly IResumeTextExtractor _resumeTextExtractor;
        private readonly ILogger<AiController> _logger;

        public AiController(
            RecruitmentDbContext context,
            IGeminiService geminiService,
            IResumeTextExtractor resumeTextExtractor,
            ILogger<AiController> logger)
        {
            _context = context;
            _geminiService = geminiService;
            _resumeTextExtractor = resumeTextExtractor;
            _logger = logger;
        }

        [HttpPost("chat")]
        [Authorize]
        public async Task<IActionResult> Chat([FromBody] ChatRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Message))
            {
                return BadRequest(new { message = "Message is required." });
            }

            var userId = GetUserId();
            if (!userId.HasValue)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }

            var role = GetUserRole();

            // Fetch context data based on the user's role
            string userContext = "";

            if (role == "Candidate")
            {
                var user = await _context.Users
                    .Include(u => u.Profile)
                    .Include(u => u.Applications)
                    .ThenInclude(a => a.Job)
                    .FirstOrDefaultAsync(u => u.Id == userId.Value);

                if (user != null)
                {
                    string[] skills = Array.Empty<string>();
                    if (user.Profile?.Skills != null)
                    {
                        try
                        {
                            skills = JsonSerializer.Deserialize<string[]>(user.Profile.Skills) ?? Array.Empty<string>();
                        }
                        catch { }
                    }

                    var apps = user.Applications.Select(a => $"- Job: \"{a.Job?.Title}\", Status: {a.Status}, Fit Score: {a.MatchingScore}%");
                    string appsList = apps.Any() ? string.Join("\n", apps) : "No applications submitted yet.";

                    userContext = $@"User: {user.FullName} (Candidate)
Email: {user.Email}
Experience: {user.Profile?.ExperienceYears ?? 0} years
Bio: {user.Profile?.Bio ?? "No bio uploaded."}
Skills: {string.Join(", ", skills)}
Submitted Applications:
{appsList}";
                }
            }
            else if (role == "Recruiter")
            {
                var user = await _context.Users
                    .Include(u => u.CreatedJobs)
                    .ThenInclude(j => j.Applications)
                    .ThenInclude(a => a.Candidate)
                    .FirstOrDefaultAsync(u => u.Id == userId.Value);

                if (user != null)
                {
                    var jobsSummary = new StringBuilder();
                    var applicantsSummary = new StringBuilder();

                    foreach (var job in user.CreatedJobs)
                    {
                        jobsSummary.AppendLine($"- Job Title: \"{job.Title}\" (Status: {job.Status}, Applicants: {job.Applications.Count})");
                        
                        foreach (var app in job.Applications)
                        {
                            applicantsSummary.AppendLine($"- Candidate: \"{app.Candidate?.FullName}\" for Job: \"{job.Title}\" (Match Score: {app.MatchingScore}%, Status: {app.Status})");
                        }
                    }

                    userContext = $@"User: {user.FullName} (Recruiter)
Email: {user.Email}
My Posted Jobs:
{(jobsSummary.Length > 0 ? jobsSummary.ToString() : "No jobs posted yet.")}
Applicants for My Jobs:
{(applicantsSummary.Length > 0 ? applicantsSummary.ToString() : "No applications received yet.")}";
                }
            }
            else if (role == "Admin")
            {
                // Admin has global context
                var totalUsers = await _context.Users.CountAsync();
                var totalJobs = await _context.Jobs.CountAsync();
                var totalApps = await _context.Applications.CountAsync();
                var totalInts = await _context.Interviews.CountAsync();

                userContext = $@"User: Administrator
System Overview Statistics:
- Total Platform Users: {totalUsers}
- Active Job Postings: {totalJobs}
- Submitted Candidate Applications: {totalApps}
- Scheduled Interviews: {totalInts}";
            }

            // Call Gemini to get the contextual reply
            try
            {
                var reply = await _geminiService.GetChatReplyAsync(request.Message, userContext, request.History);
                return Ok(new ChatResponse { Reply = reply });
            }
            catch (AiServiceNotConfiguredException)
            {
                return StatusCode(503, new { message = "AI service is not configured." });
            }
        }

        [HttpPost("translate")]
        [Authorize]
        public async Task<IActionResult> Translate([FromBody] TranslationRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Text) || string.IsNullOrWhiteSpace(request.TargetLanguage))
            {
                return BadRequest(new { message = "Text and target language are required." });
            }

            try
            {
                var translatedText = await _geminiService.TranslateTextAsync(request.Text, request.TargetLanguage);
                return Ok(new TranslationResponse { TranslatedText = translatedText });
            }
            catch (AiServiceNotConfiguredException)
            {
                return StatusCode(503, new { message = "AI service is not configured." });
            }
        }

        [HttpPost("generate-questions")]
        [Authorize(Roles = "Recruiter,Admin")]
        public async Task<IActionResult> GenerateQuestions([FromBody] GenerateQuestionsRequest request)
        {
            if (request == null || request.ApplicationId <= 0)
            {
                return BadRequest(new { message = "Valid ApplicationId is required." });
            }

            var userId = GetUserId();
            if (!userId.HasValue)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }

            var application = await _context.Applications
                .AsNoTracking()
                .Include(a => a.Job)
                .FirstOrDefaultAsync(a => a.Id == request.ApplicationId);

            if (application == null || application.Job == null ||
                !await IsAuthorizedForApplicationAsync(application, userId.Value, GetUserRole(), allowCandidate: false))
            {
                return NotFound(new { message = "Application not found." });
            }

            string resumeText = await ExtractCandidateResumeTextAsync(application.CandidateId);

            try
            {
                var result = await _geminiService.GenerateInterviewQuestionsAsync(
                    resumeText,
                    application.Job.Title ?? "Position",
                    application.Job.Description ?? string.Empty,
                    application.Job.Requirements ?? string.Empty
                );

                return Ok(result);
            }
            catch (AiServiceNotConfiguredException)
            {
                return StatusCode(503, new { message = "AI service is not configured." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate interview questions via Gemini.");
                return Ok(new InterviewQuestionsResult());
            }
        }

        [HttpPost("save-questions")]
        [Authorize(Roles = "Recruiter,Admin")]
        public async Task<IActionResult> SaveQuestions([FromBody] SaveQuestionsRequest request)
        {
            if (request == null || request.InterviewId <= 0 || string.IsNullOrEmpty(request.QuestionsJson))
            {
                return BadRequest(new { message = "Valid InterviewId and QuestionsJson are required." });
            }

            var userId = GetUserId();
            if (!userId.HasValue)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }

            var interview = await _context.Interviews
                .Include(i => i.Application)
                .ThenInclude(a => a!.Job)
                .FirstOrDefaultAsync(i => i.Id == request.InterviewId);
            var role = GetUserRole();
            if (interview == null || (!IsAdmin(role) && (interview.Application == null ||
                !await IsAuthorizedForApplicationAsync(interview.Application, userId.Value, role, allowCandidate: false))))
            {
                return NotFound(new { message = "Interview record not found." });
            }

            interview.AI_Questions = request.QuestionsJson;
            await _context.SaveChangesAsync();

            return Ok(new { message = "AI Questions saved successfully to interview record.", questionsJson = interview.AI_Questions });
        }

        [HttpPost("hiring-decision")]
        [Authorize(Roles = "Recruiter,Admin")]
        public async Task<IActionResult> GenerateHiringDecision([FromBody] GenerateQuestionsRequest request)
        {
            if (request == null || request.ApplicationId <= 0)
            {
                return BadRequest(new { message = "Valid ApplicationId is required." });
            }

            var userId = GetUserId();
            if (!userId.HasValue)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }

            var application = await _context.Applications
                .AsNoTracking()
                .Include(a => a.Job)
                .FirstOrDefaultAsync(a => a.Id == request.ApplicationId);

            if (application == null || application.Job == null ||
                !await IsAuthorizedForApplicationAsync(application, userId.Value, GetUserRole(), allowCandidate: false))
            {
                return NotFound(new { message = "Application not found." });
            }

            string resumeText = await ExtractCandidateResumeTextAsync(application.CandidateId);
            var candidate = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == application.CandidateId);

            // Fetch interview notes if available
            var interviewNotes = application.RecruiterNotes ?? string.Empty;
            var interviews = await _context.Interviews
                .AsNoTracking()
                .Where(i => i.ApplicationId == application.Id)
                .ToListAsync();

            if (interviews.Any())
            {
                var intSummaries = interviews.Select(i => $"Format: {i.Format}, Result: {i.ResultStatus}, Feedback: {i.Feedback}, Remarks: {i.Remarks}");
                interviewNotes += "\n\nInterview Evaluations:\n" + string.Join("\n", intSummaries);
            }

            try
            {
                var result = await _geminiService.GenerateHiringDecisionAsync(
                    resumeText,
                    candidate?.FullName ?? "Candidate",
                    application.Job.Title ?? "Position",
                    application.Job.Description ?? string.Empty,
                    application.Job.Requirements ?? string.Empty,
                    application.MatchingScore,
                    application.AI_Feedback ?? string.Empty,
                    interviewNotes
                );

                return Ok(result);
            }
            catch (AiServiceNotConfiguredException)
            {
                return StatusCode(503, new { message = "AI service is not configured." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate hiring decision via Gemini.");
                return Ok(new HiringDecisionResult
                {
                    Recommendation = application.MatchingScore >= 85 ? "Hire" : application.MatchingScore >= 70 ? "Consider" : "Reject",
                    ConfidenceScore = 85,
                    ExecutiveSummary = $"Fallback decision summary based on AI fit score of {application.MatchingScore}%.",
                    Strengths = new[] { "Technical match score alignment", "Domain background skills" },
                    SkillGaps = new[] { "Specific enterprise tools onboarding" },
                    Reasoning = new[] { "Score alignment with role requirements" }
                });
            }
        }

        [HttpPost("generate-offer-letter")]
        [Authorize(Roles = "Recruiter,Admin")]
        public async Task<IActionResult> GenerateOfferLetter([FromBody] GenerateQuestionsRequest request)
        {
            if (request == null || request.ApplicationId <= 0)
            {
                return BadRequest(new { message = "Valid ApplicationId is required." });
            }

            var userId = GetUserId();
            if (!userId.HasValue)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }

            var application = await _context.Applications
                .AsNoTracking()
                .Include(a => a.Job)
                .ThenInclude(j => j!.Company)
                .FirstOrDefaultAsync(a => a.Id == request.ApplicationId);

            if (application == null || application.Job == null ||
                !await IsAuthorizedForApplicationAsync(application, userId.Value, GetUserRole(), allowCandidate: false))
            {
                return NotFound(new { message = "Application not found." });
            }

            var candidate = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == application.CandidateId);

            string candidateName = candidate?.FullName ?? "Valued Candidate";
            string jobTitle = application.Job.Title ?? "Position";
            string companyName = application.Job.Company?.Name ?? application.Job.CompanyName ?? "Enterprise Organization";
            string salaryRange = string.IsNullOrEmpty(application.Job.SalaryRange) ? "Competitive Market Compensation" : application.Job.SalaryRange;
            string location = string.IsNullOrEmpty(application.Job.Location) ? "Corporate Headquarters / Remote" : application.Job.Location;
            string jobType = application.Job.JobType ?? "FullTime";
            string requirements = application.Job.Requirements ?? string.Empty;

            try
            {
                string offerLetterContent = await _geminiService.GenerateOfferLetterAsync(
                    candidateName,
                    jobTitle,
                    companyName,
                    salaryRange,
                    location,
                    jobType,
                    requirements
                );

                return Ok(new { offerLetterContent });
            }
            catch (AiServiceNotConfiguredException)
            {
                return StatusCode(503, new { message = "AI service is not configured." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate offer letter via Gemini.");
                return Ok(new { offerLetterContent = $"CONFIDENTIAL OFFER LETTER\n\nDate: {DateTime.UtcNow:MMMM dd, yyyy}\n\nTo: {candidateName}\n\nSubject: Job Offer - {jobTitle} at {companyName}\n\nDear {candidateName},\n\nWe are pleased to offer you the position of '{jobTitle}' at {companyName}.\n\nCompensation Package: {salaryRange}\nLocation: {location}\nEmployment Type: {jobType}\n\nPlease review and confirm your acceptance within 7 calendar days.\n\nSincerely,\nHR Talent Acquisition Team\n{companyName}" });
            }
        }

        [HttpPost("generate-onboarding")]
        [Authorize(Roles = "Recruiter,Admin,Candidate")]
        public async Task<IActionResult> GenerateOnboarding([FromBody] GenerateQuestionsRequest request)
        {
            if (request == null || request.ApplicationId <= 0)
            {
                return BadRequest(new { message = "Valid ApplicationId is required." });
            }

            var userId = GetUserId();
            if (!userId.HasValue)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }

            var application = await _context.Applications
                .AsNoTracking()
                .Include(a => a.Job)
                .ThenInclude(j => j!.Company)
                .FirstOrDefaultAsync(a => a.Id == request.ApplicationId);

            if (application == null || application.Job == null ||
                !await IsAuthorizedForApplicationAsync(application, userId.Value, GetUserRole(), allowCandidate: true))
            {
                return NotFound(new { message = "Application not found." });
            }

            var candidate = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == application.CandidateId);

            string candidateName = candidate?.FullName ?? "Valued Team Member";
            string jobTitle = application.Job.Title ?? "Position";
            string companyName = application.Job.Company?.Name ?? application.Job.CompanyName ?? "Enterprise Organization";
            string department = "Engineering & Technology";
            string location = string.IsNullOrEmpty(application.Job.Location) ? "Corporate HQ / Remote" : application.Job.Location;

            try
            {
                var result = await _geminiService.GenerateOnboardingPlanAsync(
                    candidateName,
                    jobTitle,
                    companyName,
                    department,
                    location
                );

                return Ok(result);
            }
            catch (AiServiceNotConfiguredException)
            {
                return StatusCode(503, new { message = "AI service is not configured." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate onboarding plan via Gemini.");
                return Ok(new OnboardingPlanResult
                {
                    WelcomeMessage = $"Welcome to {companyName}, {candidateName}! We are thrilled to have you join our team as a {jobTitle}.",
                    FirstDayAgenda = new[] { "09:30 AM - Orientation", "11:00 AM - Team Welcome", "02:00 PM - Workstation Setup" },
                    Checklist = new[] { "Upload signed offer letter", "Submit ID verification", "Complete direct deposit form" },
                    LearningPlan30Days = new[] { "Architecture walkthrough", "CI/CD setup", "Ship first minor feature" },
                    LearningPlan60Days = new[] { "Primary feature delivery", "Sprint planning participation" },
                    LearningPlan90Days = new[] { "Architectural module ownership", "PR code reviews" },
                    ManagerNote = $"Hi {candidateName}, welcome aboard! Looking forward to working with you.",
                    FAQs = new[] { "Q: Dress code? A: Smart casual.", "Q: Workstation access? A: Credentials emailed prior to Day 1." }
                });
            }
        }

        private bool IsAdmin(string role)
        {
            return User.IsInRole("Admin") || string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<bool> IsAuthorizedForApplicationAsync(Application application, int userId, string role, bool allowCandidate)
        {
            if (IsAdmin(role))
            {
                return true;
            }

            if (allowCandidate && (User.IsInRole("Candidate") || string.Equals(role, "Candidate", StringComparison.OrdinalIgnoreCase)))
            {
                return application.CandidateId == userId;
            }

            if (User.IsInRole("Recruiter") || string.Equals(role, "Recruiter", StringComparison.OrdinalIgnoreCase))
            {
                var recruiter = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
                if (recruiter == null)
                {
                    return false;
                }

                bool sameCompany = recruiter.CompanyId.HasValue &&
                                   (application.CompanyId == recruiter.CompanyId.Value ||
                                    application.Job?.CompanyId == recruiter.CompanyId.Value);
                bool ownsJob = application.Job != null && application.Job.RecruiterId == userId;
                return sameCompany || ownsJob;
            }

            return false;
        }

        private async Task<string> ExtractCandidateResumeTextAsync(int candidateId)
        {
            var profile = await _context.Profiles.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == candidateId);
            if (profile == null)
            {
                return string.Empty;
            }

            string resumeText = await _resumeTextExtractor.TryExtractFromStorageAsync(profile.ResumePath, HttpContext.RequestAborted);

            if (string.IsNullOrEmpty(resumeText))
            {
                resumeText = $"Candidate Bio: {profile.Bio}. Skills: {profile.Skills}. Experience: {profile.ExperienceYears} years.";
            }

            return resumeText;
        }

        private int? GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier)
                     ?? User.FindFirst("sub")
                     ?? User.FindFirst("id");
            if (claim != null && int.TryParse(claim.Value, out int id))
            {
                return id;
            }
            return null;
        }

        private string GetUserRole()
        {
            var claim = User.FindFirst(ClaimTypes.Role)
                     ?? User.FindFirst("role");
            return claim?.Value ?? string.Empty;
        }
    }

    public class SaveQuestionsRequest
    {
        public int InterviewId { get; set; }
        public string QuestionsJson { get; set; } = string.Empty;
    }
}
