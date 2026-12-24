using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace backend.Models
{
    public class Job
    {
        public int Id { get; set; }
        public int RecruiterId { get; set; }
        
        [JsonIgnore]
        public User? Recruiter { get; set; }
        
        [Required]
        [MaxLength(255)]
        public string Title { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? CompanyName { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;
        public string Requirements { get; set; } = string.Empty;

        [MaxLength(255)]
        public string Location { get; set; } = string.Empty;

        [MaxLength(64)]
        public string JobType { get; set; } = "FullTime"; // FullTime, PartTime, Remote, Contract

        [MaxLength(128)]
        public string SalaryRange { get; set; } = string.Empty;

        [Required]
        [MaxLength(64)]
        public string Status { get; set; } = "Open"; // Open, Closed

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public int? CompanyId { get; set; }
        public Company? Company { get; set; }
        public DateTime? ApplicationDeadline { get; set; }

        // Navigation properties
        public ICollection<Application> Applications { get; set; } = new List<Application>();
    }
}
