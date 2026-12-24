using System;
using System.ComponentModel.DataAnnotations;

namespace backend.Models
{
    public class Company
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(255)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(2048)]
        public string Logo { get; set; } = string.Empty;

        [MaxLength(255)]
        public string Industry { get; set; } = string.Empty;

        [MaxLength(255)]
        public string Website { get; set; } = string.Empty;

        [MaxLength(255)]
        public string Location { get; set; } = string.Empty;

        public string About { get; set; } = string.Empty;
    }
}
