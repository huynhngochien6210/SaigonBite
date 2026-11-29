
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using SaigonBite.Enums;

namespace SaigonBite.Models
{
    public class VerificationCode
    {
        [Key]
        public int VerificationId { get; set; }

        [Required]
        public int UserId { get; set; }

        [Required]
        [MaxLength(255)]
        public string CodeHash { get; set; } = string.Empty;

        // Twilio SMS Verification
        [MaxLength(34)]
        public string? TwilioVerificationSid { get; set; }

        public VerificationPurpose Purpose { get; set; }
            = VerificationPurpose.Registration;

        public DateTime CreatedAt { get; set; }
            = DateTime.UtcNow;

        public DateTime ExpiresAt { get; set; }

        public bool IsUsed { get; set; } = false;

        public int FailedAttempts { get; set; } = 0;

        [ForeignKey(nameof(UserId))]
        public UserAccount UserAccount { get; set; } = null!;
    }
}
