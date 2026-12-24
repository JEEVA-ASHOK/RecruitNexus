using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using backend.Data;
using backend.Models;
using backend.DTOs;
using backend.Services;

namespace backend.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AuthController : ControllerBase
    {
        private readonly RecruitmentDbContext _context;
        private readonly IGeminiService _geminiService;
        private readonly IConfiguration _configuration;
        private readonly IEmailService _emailService;
        private readonly IWebHostEnvironment _env;
        private readonly IFileStorageService _fileStorage;
        private readonly IResumeTextExtractor _resumeTextExtractor;
        private readonly ILogger<AuthController> _logger;
        private readonly PasswordHasher<User> _passwordHasher;

        public AuthController(
            RecruitmentDbContext context,
            IGeminiService geminiService,
            IConfiguration configuration,
            IEmailService emailService,
            IWebHostEnvironment env,
            IFileStorageService fileStorage,
            IResumeTextExtractor resumeTextExtractor,
            ILogger<AuthController> logger)
        {
            _context = context;
            _geminiService = geminiService;
            _configuration = configuration;
            _emailService = emailService;
            _env = env;
            _fileStorage = fileStorage;
            _resumeTextExtractor = resumeTextExtractor;
            _logger = logger;
            _passwordHasher = new PasswordHasher<User>();
        }

        [HttpPost("register")]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> Register([FromBody] RegisterRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            {
                return BadRequest(new { message = "Email and Password are required." });
            }

            // Enforce strict server-side role allowlist; reject Admin and unknown roles on public registration
            var trimmedRole = (request.Role ?? string.Empty).Trim();
            string roleNormalized;
            if (trimmedRole.Equals("candidate", StringComparison.OrdinalIgnoreCase))
            {
                roleNormalized = "Candidate";
            }
            else if (trimmedRole.Equals("recruiter", StringComparison.OrdinalIgnoreCase))
            {
                roleNormalized = "Recruiter";
            }
            else if (trimmedRole.Equals("admin", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { message = "Public registration for Admin role is not allowed." });
            }
            else
            {
                return BadRequest(new { message = "Invalid role. Only Candidate and Recruiter roles are allowed." });
            }

            var emailLower = request.Email.Trim().ToLower();
            if (await _context.Users.AnyAsync(u => u.Email.ToLower() == emailLower))
            {
                return BadRequest(new { message = "Email already registered." });
            }

            var user = new User
            {
                Email = emailLower,
                FullName = request.FullName,
                Role = roleNormalized
            };

            if (user.Role == "Recruiter")
            {
                var companyName = string.IsNullOrWhiteSpace(request.FullName) ? "Independent Recruiter" : request.FullName.Trim();
                var company = await _context.Companies.FirstOrDefaultAsync(c => c.Name.ToLower() == companyName.ToLower());
                if (company == null)
                {
                    company = new Company { Name = companyName };
                    _context.Companies.Add(company);
                    await _context.SaveChangesAsync();
                }
                user.CompanyId = company.Id;
            }

            user.PasswordHash = _passwordHasher.HashPassword(user, request.Password);

            _context.Users.Add(user);
            await _context.SaveChangesAsync();

            // Create empty profile if Candidate
            if (user.Role == "Candidate")
            {
                var profile = new Profile
                {
                    UserId = user.Id,
                    Bio = "No bio added yet.",
                    Skills = "[]",
                    ExperienceYears = 0,
                    ResumePath = "",
                    AI_Summary = ""
                };
                _context.Profiles.Add(profile);
                await _context.SaveChangesAsync();
            }

            if (user.Role == "Candidate")
            {
                var welcomeSubject = "Welcome to RecruitNexus!";
                var welcomeBody = $@"
                    <div style='font-family: Arial, sans-serif; max-width: 600px; margin: auto; padding: 20px; border: 1px solid #eee; border-radius: 10px;'>
                        <h2 style='color: #0056b3;'>Welcome to RecruitNexus, {user.FullName}!</h2>
                        <p>Thank you for registering on our platform as a candidate.</p>
                        <p>You can now log in, upload your PDF resume, view automatic AI resume alignments, save jobs of interest, and apply for open positions.</p>
                        <br/>
                        <p>Best regards,<br/><strong>The RecruitNexus Team</strong></p>
                    </div>";
                await _emailService.SendEmailAsync(user.Email, welcomeSubject, welcomeBody);
            }

            return Ok(new { message = "Registration successful." });
        }

        [HttpPost("login")]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> Login([FromBody] LoginRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            {
                return BadRequest(new { message = "Email and Password are required." });
            }

            var emailLower = request.Email.Trim().ToLower();
            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email.ToLower() == emailLower);
            if (user == null)
            {
                return Unauthorized(new { message = "Invalid email or password." });
            }

            var verificationResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
            if (verificationResult == PasswordVerificationResult.Failed)
            {
                return Unauthorized(new { message = "Invalid email or password." });
            }

            var token = JwtHelper.GenerateJwtToken(user, _configuration, _env);

            // Send non-blocking login notification email for candidate logins
            if (user.Role == "Candidate" && !string.IsNullOrWhiteSpace(user.Email))
            {
                var loginEmail = user.Email;
                var fullName = user.FullName;
                var loginTimeIst = DateTime.UtcNow.AddHours(5).AddMinutes(30).ToString("f");

                _ = Task.Run(async () =>
                {
                    try
                    {
                        var subject = "Security Alert: Successful Login to RecruitNexus";
                        var body = $@"
                            <div style='font-family: Arial, sans-serif; max-width: 600px; margin: auto; padding: 20px; border: 1px solid #eee; border-radius: 10px;'>
                                <h2 style='color: #0056b3;'>New Account Login Detected</h2>
                                <p>Dear {fullName},</p>
                                <p>Your RecruitNexus candidate account was successfully logged in.</p>
                                <p><strong>Login Date & Time (IST):</strong> {loginTimeIst}</p>
                                <p><strong>Security Message:</strong> If this login was authorized by you, no further action is required. If you did not initiate this login, please reset your password immediately.</p>
                                <br/>
                                <p>Best regards,<br/><strong>The RecruitNexus Security Team</strong></p>
                            </div>";

                        await _emailService.SendEmailAsync(loginEmail, subject, body);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[LOGIN EMAIL WARNING] Failed to dispatch login notification.");
                    }
                });
            }

            return Ok(new LoginResponse
            {
                Token = token,
                UserId = user.Id,
                Email = user.Email,
                FullName = user.FullName,
                Role = user.Role
            });
        }

        [HttpGet("profile")]
        [Authorize]
        public async Task<IActionResult> GetProfile()
        {
            try
            {
                var userId = GetUserId();
                var user = await _context.Users
                    .AsNoTracking()
                    .Include(u => u.Profile)
                    .FirstOrDefaultAsync(u => u.Id == userId);

                if (user == null) return NotFound(new { message = "User not found." });

                string[] skillsArray = Array.Empty<string>();
                if (user.Profile?.Skills != null)
                {
                    try
                    {
                        skillsArray = JsonSerializer.Deserialize<string[]>(user.Profile.Skills) ?? Array.Empty<string>();
                    }
                    catch { }
                }

                // Default FirstName and LastName from user.FullName if not set in profile
                var defaultFirstName = "";
                var defaultLastName = "";
                if (!string.IsNullOrWhiteSpace(user.FullName))
                {
                    var nameParts = user.FullName.Trim().Split(' ', 2);
                    defaultFirstName = nameParts[0];
                    if (nameParts.Length > 1) defaultLastName = nameParts[1];
                }

                return Ok(new UserProfileDto
                {
                    UserId = user.Id,
                    Email = user.Email,
                    FullName = user.FullName,
                    Role = user.Role,
                    Bio = user.Profile?.Bio ?? "",
                    Skills = skillsArray,
                    ExperienceYears = user.Profile?.ExperienceYears ?? 0,
                    ResumePath = user.Profile?.ResumePath ?? "",
                    HasProfilePhoto = !string.IsNullOrWhiteSpace(user.Profile?.ProfilePhotoKey),
                    Education = user.Profile?.Education ?? "",
                    AI_Summary = user.Profile?.AI_Summary ?? "",
                    FirstName = !string.IsNullOrWhiteSpace(user.Profile?.FirstName) ? user.Profile!.FirstName : defaultFirstName,
                    LastName = !string.IsNullOrWhiteSpace(user.Profile?.LastName) ? user.Profile!.LastName : defaultLastName,
                    Gender = user.Profile?.Gender ?? "",
                    DateOfBirth = user.Profile?.DateOfBirth ?? "",
                    PhoneNumber = user.Profile?.PhoneNumber ?? "",
                    Address = user.Profile?.Address ?? "",
                    City = user.Profile?.City ?? "",
                    Country = user.Profile?.Country ?? ""
                });
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }
        }

        [HttpPut("profile")]
        [Authorize]
        public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request)
        {
            try
            {
                var userId = GetUserId();
                var profile = await _context.Profiles.FirstOrDefaultAsync(p => p.UserId == userId);
                if (profile == null)
                {
                    return NotFound(new { message = "Profile not found." });
                }

                profile.Bio = request.Bio;
                profile.Skills = JsonSerializer.Serialize(request.Skills);
                profile.ExperienceYears = request.ExperienceYears;
                profile.Education = request.Education;

                if (request.FirstName != null) profile.FirstName = request.FirstName;
                if (request.LastName != null) profile.LastName = request.LastName;
                if (request.Gender != null) profile.Gender = request.Gender;
                if (request.DateOfBirth != null) profile.DateOfBirth = request.DateOfBirth;
                if (request.PhoneNumber != null) profile.PhoneNumber = request.PhoneNumber;
                if (request.Address != null) profile.Address = request.Address;
                if (request.City != null) profile.City = request.City;
                if (request.Country != null) profile.Country = request.Country;

                await _context.SaveChangesAsync();
                return Ok(new { message = "Profile updated successfully." });
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }
        }

        [HttpPut("profile/personal-info")]
        [Authorize]
        public async Task<IActionResult> UpdatePersonalProfile([FromBody] UpdatePersonalProfileRequest request)
        {
            try
            {
                var userId = GetUserId();
                var user = await _context.Users
                    .Include(u => u.Profile)
                    .FirstOrDefaultAsync(u => u.Id == userId);

                if (user == null) return NotFound(new { message = "User not found." });

                if (user.Profile == null)
                {
                    user.Profile = new Profile { UserId = user.Id };
                    _context.Profiles.Add(user.Profile);
                }

                var p = user.Profile;
                if (request.FirstName != null) p.FirstName = request.FirstName.Trim();
                if (request.LastName != null) p.LastName = request.LastName.Trim();
                if (request.Gender != null) p.Gender = request.Gender;
                if (request.DateOfBirth != null) p.DateOfBirth = request.DateOfBirth;

                var phoneVal = request.Phone ?? request.PhoneNumber;
                if (phoneVal != null) p.PhoneNumber = phoneVal.Trim();

                if (request.Address != null) p.Address = request.Address.Trim();
                if (request.City != null) p.City = request.City.Trim();
                if (request.Country != null) p.Country = request.Country.Trim();

                // Keep user.FullName in sync if names are provided
                if (!string.IsNullOrWhiteSpace(p.FirstName) || !string.IsNullOrWhiteSpace(p.LastName))
                {
                    user.FullName = $"{p.FirstName ?? ""} {p.LastName ?? ""}".Trim();
                }

                await _context.SaveChangesAsync();

                string[] skillsArray = Array.Empty<string>();
                if (p.Skills != null)
                {
                    try
                    {
                        skillsArray = JsonSerializer.Deserialize<string[]>(p.Skills) ?? Array.Empty<string>();
                    }
                    catch { }
                }

                return Ok(new UserProfileDto
                {
                    UserId = user.Id,
                    Email = user.Email,
                    FullName = user.FullName,
                    Role = user.Role,
                    Bio = p.Bio ?? "",
                    Skills = skillsArray,
                    ExperienceYears = p.ExperienceYears,
                    ResumePath = p.ResumePath ?? "",
                    HasProfilePhoto = !string.IsNullOrWhiteSpace(p.ProfilePhotoKey),
                    Education = p.Education ?? "",
                    AI_Summary = p.AI_Summary ?? "",
                    FirstName = p.FirstName ?? "",
                    LastName = p.LastName ?? "",
                    Gender = p.Gender ?? "",
                    DateOfBirth = p.DateOfBirth ?? "",
                    PhoneNumber = p.PhoneNumber ?? "",
                    Address = p.Address ?? "",
                    City = p.City ?? "",
                    Country = p.Country ?? ""
                });
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update personal profile.");
                return BadRequest(new { message = "Unable to save personal information. Please verify input values and try again." });
            }
        }

        [HttpPost("profile/photo")]
        [Authorize]
        public async Task<IActionResult> UploadProfilePhoto(IFormFile file)
        {
            string? uploadedToken = null;
            try
            {
                if (file == null || file.Length == 0)
                {
                    return BadRequest(new { message = "No photo file provided." });
                }

                // Validate 5 MB max size
                if (file.Length > 5 * 1024 * 1024)
                {
                    return BadRequest(new { message = "Image size must be 5 MB or less." });
                }

                string extension = Path.GetExtension(file.FileName).ToLowerInvariant();
                string[] allowedExtensions = { ".jpg", ".jpeg", ".png", ".webp" };
                if (!allowedExtensions.Contains(extension))
                {
                    return BadRequest(new { message = "Only JPG, JPEG, PNG, and WEBP formats are allowed." });
                }

                if (!IsMimeAllowedForExtension(file.ContentType, extension))
                {
                    return BadRequest(new { message = "File content type does not match the allowed image extension." });
                }

                byte[] fileBytes;
                using (var ms = new MemoryStream())
                {
                    await file.CopyToAsync(ms);
                    fileBytes = ms.ToArray();
                }

                if (!HasValidImageSignature(fileBytes, extension))
                {
                    return BadRequest(new { message = "Invalid or spoofed image file signature." });
                }

                var userId = GetUserId();
                var user = await _context.Users
                    .Include(u => u.Profile)
                    .FirstOrDefaultAsync(u => u.Id == userId);
                if (user == null)
                {
                    return Unauthorized(new { message = "Session expired or invalid user context." });
                }

                if (user.Profile == null)
                {
                    user.Profile = new Profile { UserId = user.Id };
                    _context.Profiles.Add(user.Profile);
                }

                string? previousPhotoKey = user.Profile.ProfilePhotoKey;
                var fileToken = StorageTokenHelper.GenerateOpaqueToken(StorageCategory.ProfilePhoto, extension);
                string normalizedMime = StorageTokenHelper.GetMimeType(StorageCategory.ProfilePhoto, fileToken);

                await using (var uploadStream = new MemoryStream(fileBytes, writable: false))
                {
                    await _fileStorage.UploadAsync(
                        StorageCategory.ProfilePhoto,
                        fileToken,
                        uploadStream,
                        normalizedMime,
                        HttpContext.RequestAborted);
                }
                uploadedToken = fileToken;

                user.Profile.ProfilePhotoKey = fileToken;
                await _context.SaveChangesAsync();

                // Delete replaced photo only after database persistence succeeds
                if (!string.IsNullOrWhiteSpace(previousPhotoKey) &&
                    !string.Equals(previousPhotoKey, uploadedToken, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        await _fileStorage.DeleteAsync(StorageCategory.ProfilePhoto, previousPhotoKey, CancellationToken.None);
                    }
                    catch (Exception cleanupEx)
                    {
                        _logger.LogWarning("Failed to clean up replaced profile photo ({ErrorType}).", cleanupEx.GetType().Name);
                    }
                }

                return Ok(new
                {
                    message = "Profile photo validated and uploaded successfully.",
                    hasProfilePhoto = true,
                    userId = userId
                });
            }
            catch (StorageNotConfiguredException)
            {
                return StatusCode(503, new { message = "Object storage service is not configured." });
            }
            catch (UnauthorizedAccessException)
            {
                if (!string.IsNullOrEmpty(uploadedToken))
                {
                    try { await _fileStorage.DeleteAsync(StorageCategory.ProfilePhoto, uploadedToken, CancellationToken.None); } catch { }
                }
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrEmpty(uploadedToken))
                {
                    try { await _fileStorage.DeleteAsync(StorageCategory.ProfilePhoto, uploadedToken, CancellationToken.None); } catch { }
                }
                _logger.LogError(ex, "Failed to upload profile photo.");
                return StatusCode(500, new { message = "An error occurred while uploading profile photo." });
            }
        }

        [HttpGet("profile/photo")]
        [Authorize]
        public async Task<IActionResult> GetOwnProfilePhoto()
        {
            try
            {
                int callerId = GetUserId();
                return await ServeProfilePhotoAsync(callerId, callerId);
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }
        }

        [HttpGet("profile/photo/{userId:int}")]
        [Authorize]
        public async Task<IActionResult> GetUserProfilePhoto(int userId)
        {
            try
            {
                int callerId = GetUserId();
                return await ServeProfilePhotoAsync(callerId, userId);
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }
        }

        private async Task<IActionResult> ServeProfilePhotoAsync(int callerId, int targetUserId)
        {
            var role = User.FindFirst(ClaimTypes.Role)?.Value ?? User.FindFirst("role")?.Value ?? string.Empty;
            bool isAdmin = User.IsInRole("Admin") || string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase);

            if (!isAdmin && targetUserId != callerId)
            {
                if (string.Equals(role, "Recruiter", StringComparison.OrdinalIgnoreCase))
                {
                    var recruiter = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == callerId);
                    int? recruiterCompanyId = recruiter?.CompanyId;

                    bool isAuthorizedApplicant = await _context.Applications.AnyAsync(a =>
                        a.CandidateId == targetUserId &&
                        ((recruiterCompanyId != null && (a.CompanyId == recruiterCompanyId || (a.Job != null && a.Job.CompanyId == recruiterCompanyId))) ||
                         (a.Job != null && a.Job.RecruiterId == callerId))
                    );

                    if (!isAuthorizedApplicant)
                    {
                        return NotFound(new { message = "Profile photo not found." });
                    }
                }
                else
                {
                    return NotFound(new { message = "Profile photo not found." });
                }
            }

            var profile = await _context.Profiles.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == targetUserId);
            if (profile == null || string.IsNullOrWhiteSpace(profile.ProfilePhotoKey))
            {
                return NotFound(new { message = "Profile photo not found." });
            }

            string cleanToken;
            try
            {
                cleanToken = StorageTokenHelper.ValidateToken(StorageCategory.ProfilePhoto, profile.ProfilePhotoKey);
            }
            catch (InvalidStorageTokenException)
            {
                return NotFound(new { message = "Profile photo not found." });
            }

            StorageDownloadResult? storedPhoto;
            try
            {
                storedPhoto = await _fileStorage.OpenReadAsync(StorageCategory.ProfilePhoto, cleanToken, HttpContext.RequestAborted);
            }
            catch (StorageNotConfiguredException)
            {
                return StatusCode(503, new { message = "Object storage service is not configured." });
            }

            if (storedPhoto == null)
            {
                return NotFound(new { message = "Profile photo not found." });
            }

            HttpContext.Response.RegisterForDispose(storedPhoto);

            string mimeType = StorageTokenHelper.GetMimeType(StorageCategory.ProfilePhoto, cleanToken);
            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["Cache-Control"] = "private, no-store";
            Response.Headers.Append("Content-Disposition", "inline");
            return File(storedPhoto.Content, mimeType);
        }

        [HttpPost("profile/resume")]
        [Authorize]
        public async Task<IActionResult> UploadResume(IFormFile file)
        {
            string? uploadedToken = null;
            try
            {
                if (file == null || file.Length == 0)
                {
                    return BadRequest(new { message = "No file uploaded." });
                }

                // Validate 5 MB file size limit
                if (file.Length > 5 * 1024 * 1024)
                {
                    return BadRequest(new { message = "Resume file size must be 5 MB or less." });
                }

                var userId = GetUserId();
                var profile = await _context.Profiles.FirstOrDefaultAsync(p => p.UserId == userId);
                if (profile == null)
                {
                    return BadRequest(new { message = "Only candidates can upload resumes." });
                }

                string extension = Path.GetExtension(file.FileName).ToLowerInvariant();
                string[] allowedExtensions = { ".pdf", ".docx", ".txt" };
                if (!allowedExtensions.Contains(extension))
                {
                    return BadRequest(new { message = "Only PDF, DOCX, and TXT resume files are supported." });
                }

                if (!IsMimeAllowedForExtension(file.ContentType, extension))
                {
                    return BadRequest(new { message = "File content type does not match the allowed resume extension." });
                }

                byte[] fileBytes;
                using (var ms = new MemoryStream())
                {
                    await file.CopyToAsync(ms);
                    fileBytes = ms.ToArray();
                }

                if (!HasValidResumeSignature(fileBytes, extension))
                {
                    return BadRequest(new { message = "Invalid or spoofed resume file signature." });
                }

                // Extract text strictly in memory BEFORE uploading to object storage
                string extractedText;
                try
                {
                    await using var parseStream = new MemoryStream(fileBytes, writable: false);
                    extractedText = await _resumeTextExtractor.ExtractTextAsync(parseStream, extension, HttpContext.RequestAborted);
                }
                catch (InvalidResumeDocumentException ex)
                {
                    return BadRequest(new { message = ex.Message });
                }

                if (string.IsNullOrWhiteSpace(extractedText))
                {
                    return BadRequest(new { message = "Could not extract text from the resume. Please ensure it is not scanned/image-only." });
                }

                // Call Gemini for detailed analysis before writing object
                var analysis = await _geminiService.GenerateResumeAnalysisAsync(extractedText, "Software Engineer", "Full stack developer role", "React, C#, SQL, REST APIs");

                var fileToken = StorageTokenHelper.GenerateOpaqueToken(StorageCategory.Resume, extension);
                string normalizedMime = StorageTokenHelper.GetMimeType(StorageCategory.Resume, fileToken);

                await using (var uploadStream = new MemoryStream(fileBytes, writable: false))
                {
                    await _fileStorage.UploadAsync(
                        StorageCategory.Resume,
                        fileToken,
                        uploadStream,
                        normalizedMime,
                        HttpContext.RequestAborted);
                }
                uploadedToken = fileToken;

                // Update candidate profile storage token (do not delete prior objects referenced by applications)
                profile.ResumePath = fileToken;
                profile.AI_Summary = $"Resume parsed on {DateTime.UtcNow:g}. ATS Score: {analysis.AtsScore}%.";
                await _context.SaveChangesAsync();

                return Ok(new
                {
                    message = "Resume uploaded and analyzed successfully.",
                    resumePath = fileToken,
                    analysis = analysis
                });
            }
            catch (StorageNotConfiguredException)
            {
                return StatusCode(503, new { message = "Object storage service is not configured." });
            }
            catch (AiServiceNotConfiguredException)
            {
                if (!string.IsNullOrEmpty(uploadedToken))
                {
                    try { await _fileStorage.DeleteAsync(StorageCategory.Resume, uploadedToken, CancellationToken.None); } catch { }
                }
                return StatusCode(503, new { message = "AI service is not configured." });
            }
            catch (UnauthorizedAccessException)
            {
                if (!string.IsNullOrEmpty(uploadedToken))
                {
                    try { await _fileStorage.DeleteAsync(StorageCategory.Resume, uploadedToken, CancellationToken.None); } catch { }
                }
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }
            catch
            {
                if (!string.IsNullOrEmpty(uploadedToken))
                {
                    try { await _fileStorage.DeleteAsync(StorageCategory.Resume, uploadedToken, CancellationToken.None); } catch { }
                }
                throw;
            }
        }

        private static bool IsMimeAllowedForExtension(string? rawContentType, string extension)
        {
            string mime = (rawContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
            return extension switch
            {
                ".jpg" or ".jpeg" => mime is "image/jpeg" or "image/jpg" or "image/pjpeg",
                ".png" => mime == "image/png",
                ".webp" => mime == "image/webp",
                ".pdf" => mime == "application/pdf",
                ".docx" => mime == "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".txt" => mime == "text/plain",
                _ => false
            };
        }

        private static bool HasValidImageSignature(byte[] bytes, string extension)
        {
            return extension switch
            {
                ".jpg" or ".jpeg" => bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF,
                ".png" => bytes.Length >= 8 &&
                          bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
                          bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A,
                ".webp" => bytes.Length >= 12 &&
                           bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
                           bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50,
                _ => false
            };
        }

        private static bool HasValidResumeSignature(byte[] bytes, string extension)
        {
            return extension switch
            {
                ".pdf" => bytes.Length >= 5 &&
                          bytes[0] == 0x25 && bytes[1] == 0x50 && bytes[2] == 0x44 && bytes[3] == 0x46 && bytes[4] == 0x2D, // %PDF-
                ".docx" => bytes.Length >= 4 &&
                           bytes[0] == 0x50 && bytes[1] == 0x4B && bytes[2] == 0x03 && bytes[3] == 0x04, // PK\x03\x04
                ".txt" => IsValidPlainTextBytes(bytes),
                _ => false
            };
        }

        private static bool IsValidPlainTextBytes(byte[] bytes)
        {
            foreach (byte b in bytes)
            {
                if (b == 0x00) return false;
                if (b < 0x20 && b != (byte)'\t' && b != (byte)'\r' && b != (byte)'\n') return false;
            }
            return true;
        }

        [HttpPost("profile/analyze-resume")]
        [Authorize]
        public async Task<IActionResult> AnalyzeSavedResume([FromQuery] int? jobId)
        {
            try
            {
                var userId = GetUserId();
                var profile = await _context.Profiles.FirstOrDefaultAsync(p => p.UserId == userId);
                if (profile == null || string.IsNullOrWhiteSpace(profile.ResumePath))
                {
                    return BadRequest(new { message = "No resume found. Please upload a resume first." });
                }

                string cleanToken;
                try
                {
                    cleanToken = StorageTokenHelper.ValidateToken(StorageCategory.Resume, profile.ResumePath);
                }
                catch (InvalidStorageTokenException)
                {
                    return BadRequest(new { message = "Stored resume reference is invalid." });
                }

                await using var download = await _fileStorage.OpenReadAsync(StorageCategory.Resume, cleanToken, HttpContext.RequestAborted);
                if (download == null)
                {
                    return NotFound(new { message = "Uploaded resume file was not found." });
                }

                string extractedText;
                try
                {
                    extractedText = await _resumeTextExtractor.ExtractTextAsync(download.Content, cleanToken, HttpContext.RequestAborted);
                }
                catch (InvalidResumeDocumentException ex)
                {
                    return BadRequest(new { message = ex.Message });
                }

                if (string.IsNullOrWhiteSpace(extractedText))
                {
                    return BadRequest(new { message = "Could not extract text from the stored resume file." });
                }

                string jobTitle = "Software Engineer";
                string jobDesc = "Full stack software development role.";
                string jobReqs = "React, C#, SQL, REST APIs.";

                if (jobId.HasValue && jobId.Value > 0)
                {
                    var targetJob = await _context.Jobs.FirstOrDefaultAsync(j => j.Id == jobId.Value);
                    if (targetJob != null)
                    {
                        jobTitle = targetJob.Title;
                        jobDesc = targetJob.Description;
                        jobReqs = targetJob.Requirements;
                    }
                }

                var analysis = await _geminiService.GenerateResumeAnalysisAsync(extractedText, jobTitle, jobDesc, jobReqs);
                return Ok(analysis);
            }
            catch (StorageNotConfiguredException)
            {
                return StatusCode(503, new { message = "Object storage service is not configured." });
            }
            catch (AiServiceNotConfiguredException)
            {
                return StatusCode(503, new { message = "AI service is not configured." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to analyze saved resume.");
                return StatusCode(500, new { message = "An error occurred while analyzing the resume." });
            }
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier)
                     ?? User.FindFirst("sub")
                     ?? User.FindFirst("id");
            if (claim != null && int.TryParse(claim.Value, out int id))
            {
                return id;
            }
            throw new UnauthorizedAccessException("User context is missing.");
        }

        [HttpPost("forgot-password")]
        [AllowAnonymous]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Email))
            {
                return BadRequest(new { message = "Email is required." });
            }

            var emailLower = request.Email.Trim().ToLower();
            var user = await _context.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == emailLower);

            if (user != null)
            {
                // Generate a cryptographically secure random token (64 hex characters)
                var bytes = new byte[32];
                using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
                {
                    rng.GetBytes(bytes);
                }
                var token = Convert.ToHexString(bytes).ToLower();

                // Save token with 15-minute expiration
                user.PasswordResetToken = token;
                user.ResetTokenExpiry = DateTime.UtcNow.AddMinutes(15);
                await _context.SaveChangesAsync();

                // Resolve Frontend Base URL dynamically using first non-empty, trimmed value
                var frontendBaseUrl = new[]
                {
                    _configuration["Frontend:BaseUrl"],
                    Environment.GetEnvironmentVariable("Frontend__BaseUrl"),
                    _configuration["FRONTEND_BASE_URL"],
                    Environment.GetEnvironmentVariable("FRONTEND_BASE_URL")
                }
                .Select(v => v?.Trim())
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

                if (string.IsNullOrWhiteSpace(frontendBaseUrl))
                {
                    if (_env.IsDevelopment())
                    {
                        frontendBaseUrl = "http://localhost:5173";
                    }
                    else
                    {
                        _logger.LogError("Frontend:BaseUrl is not configured for production.");
                        return StatusCode(500, new { message = "Password reset service is temporarily unavailable due to server configuration." });
                    }
                }

                frontendBaseUrl = frontendBaseUrl.Trim().TrimEnd('/');
                var resetLink = $"{frontendBaseUrl}/reset-password?token={Uri.EscapeDataString(token)}";

                // Dispatch Email Notification using existing IEmailService
                try
                {
                    var subject = "RecruitNexus Password Reset Request";
                    var body = $@"
                        <div style='font-family: Arial, sans-serif; max-width: 600px; margin: auto; padding: 20px; border: 1px solid #eee; border-radius: 10px;'>
                            <h2 style='color: #0056b3;'>Password Reset Request</h2>
                            <p>Dear User,</p>
                            <p>We received a request to reset your password for your RecruitNexus account. Click the button below to reset it:</p>
                            <div style='text-align: center; margin: 30px 0;'>
                                <a href='{resetLink}' style='background-color: #0056b3; color: white; padding: 12px 25px; text-decoration: none; border-radius: 5px; font-weight: bold;'>Reset Password</a>
                            </div>
                            <p>This link will expire in 15 minutes.</p>
                            <p>If you did not request a password reset, please ignore this email.</p>
                            <br/>
                            <p>Best regards,<br/><strong>The RecruitNexus Team</strong></p>
                        </div>";

                    await _emailService.SendEmailAsync(user.Email, subject, body);
                }
                catch (Exception)
                {
                    // Silently log and swallow exception to never crash the API or rollback DB
                }
            }

            // Always return a generic message to prevent email enumeration/harvesting attacks
            return Ok(new { message = "If the email is registered, a password reset link has been sent." });
        }

        [HttpPost("reset-password")]
        [AllowAnonymous]
        [EnableRateLimiting("auth")]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Token) || 
                string.IsNullOrWhiteSpace(request.NewPassword) || 
                string.IsNullOrWhiteSpace(request.ConfirmPassword))
            {
                return BadRequest(new { message = "All fields are required." });
            }

            if (request.NewPassword != request.ConfirmPassword)
            {
                return BadRequest(new { message = "Passwords do not match." });
            }

            // Validate password strength: minimum 6 characters
            if (request.NewPassword.Length < 6)
            {
                return BadRequest(new { message = "Password must be at least 6 characters long." });
            }

            var user = await _context.Users.FirstOrDefaultAsync(u => u.PasswordResetToken == request.Token);

            if (user == null || !user.ResetTokenExpiry.HasValue || user.ResetTokenExpiry.Value < DateTime.UtcNow)
            {
                return BadRequest(new { message = "Invalid or expired password reset link." });
            }

            // Hash the new password and update
            user.PasswordHash = _passwordHasher.HashPassword(user, request.NewPassword);

            // Invalidate the reset token immediately
            user.PasswordResetToken = null;
            user.ResetTokenExpiry = null;

            await _context.SaveChangesAsync();

            return Ok(new { message = "Password has been successfully reset." });
        }

        [HttpPost("change-password")]
        [Authorize]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.CurrentPassword) || string.IsNullOrWhiteSpace(request.NewPassword))
            {
                return BadRequest(new { message = "Current password and new password are required." });
            }

            if (request.NewPassword.Length < 6)
            {
                return BadRequest(new { message = "New password must be at least 6 characters long." });
            }

            try
            {
                var userId = GetUserId();
                var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == userId);
                if (user == null)
                {
                    return NotFound(new { message = "User not found." });
                }

                // Verify current password
                var verificationResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword);
                if (verificationResult == PasswordVerificationResult.Failed)
                {
                    return BadRequest(new { message = "Current password is incorrect." });
                }

                // Hash new password and save to database
                user.PasswordHash = _passwordHasher.HashPassword(user, request.NewPassword);
                await _context.SaveChangesAsync();

                _logger.LogInformation("Password updated successfully for User ID {UserId} ({Email})", user.Id, user.Email);
                return Ok(new { message = "Password updated successfully." });
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "Session expired or invalid user context." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to change password.");
                return StatusCode(500, new { message = "An error occurred while updating password." });
            }
        }
    }

    public class ForgotPasswordRequest
    {
        public string Email { get; set; } = string.Empty;
    }

    public class ResetPasswordRequest
    {
        public string Token { get; set; } = string.Empty;
        public string NewPassword { get; set; } = string.Empty;
        public string ConfirmPassword { get; set; } = string.Empty;
    }
}
