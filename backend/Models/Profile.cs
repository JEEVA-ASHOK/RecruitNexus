using System;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace backend.Models
{
    public class Profile
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        
        [JsonIgnore]
        public User? User { get; set; }
        
        public string Bio { get; set; } = string.Empty;
        public string Skills { get; set; } = "[]"; // JSON array representation of skills
        public int ExperienceYears { get; set; } = 0;

        [MaxLength(512)]
        public string ResumePath { get; set; } = string.Empty;

        [MaxLength(512)]
        public string? ProfilePhotoKey { get; set; }

        [MaxLength(255)]
        public string Education { get; set; } = string.Empty;

        public string AI_Summary { get; set; } = string.Empty;

        // Phase 2 Personal Information Fields
        [MaxLength(255)]
        public string? FirstName { get; set; }

        [MaxLength(255)]
        public string? LastName { get; set; }

        [MaxLength(64)]
        public string? Gender { get; set; }

        [MaxLength(64)]
        public string? DateOfBirth { get; set; }

        [MaxLength(64)]
        public string? PhoneNumber { get; set; }

        [MaxLength(512)]
        public string? Address { get; set; }

        [MaxLength(255)]
        public string? City { get; set; }

        [MaxLength(255)]
        public string? Country { get; set; }
    }
}
