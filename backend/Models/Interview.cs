using System;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace backend.Models
{
    public class Interview
    {
        public int Id { get; set; }
        public int ApplicationId { get; set; }
        public Application? Application { get; set; }

        public int InterviewerId { get; set; }
        public User? Interviewer { get; set; }

        public DateTime InterviewDate { get; set; }

        [MaxLength(64)]
        public string? Format { get; set; } = "Online"; // Online, InPerson

        [MaxLength(1024)]
        public string? MeetingLink { get; set; } = string.Empty;

        public string? Notes { get; set; } = string.Empty;
        public string? AI_Questions { get; set; } = string.Empty; // Store generated questions

        [MaxLength(64)]
        public string? Status { get; set; } = "Scheduled"; // Scheduled, Completed, Cancelled

        [MaxLength(255)]
        public string? HrName { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? HrEmail { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? HrPhone { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? CompanyName { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? OfficeAddress { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? Venue { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? ReportingTime { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? DressCode { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? RequiredDocuments { get; set; } = string.Empty;

        [MaxLength(64)]
        public string? CandidateConfirmation { get; set; } = "Pending"; // Pending, Confirmed, CannotAttend, RescheduleRequested

        [MaxLength(64)]
        public string? ResultStatus { get; set; } = "Pending"; // Selected, Rejected, OnHold, NextRound, Pending

        public string? Feedback { get; set; } = string.Empty;
        public string? Remarks { get; set; } = string.Empty;
        public bool ReminderSent { get; set; } = false;
    }
}
