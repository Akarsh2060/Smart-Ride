using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Tracks the payment for a single trip (or a shared-ride participant's share).
    /// One-to-one with TripModel.
    /// </summary>
    public class Payment
    {
        [Key]
        public int Payment_ID { get; set; }

        // FK → TripModel
        public int Trip_ID { get; set; }

        [ForeignKey(nameof(Trip_ID))]
        public TripModel? Trip { get; set; }

        /// <summary>Fare the passenger was charged after any shared-ride discount.</summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal AmountCharged { get; set; }

        /// <summary>Original solo fare before sharing discounts.</summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal OriginalFare { get; set; }

        /// <summary>Discount amount applied (OriginalFare - AmountCharged).</summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal DiscountAmount { get; set; }

        /// <summary>
        /// Final payable fare after sharing (mirrors AmountCharged for shared rides).
        /// Equals OriginalFare when sharing never occurred.
        /// </summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal? CurrentFare { get; set; }

        /// <summary>OriginalFare − CurrentFare (same as DiscountAmount when charged).</summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal? Savings { get; set; }

        /// <summary>Savings as a percentage of OriginalFare [0–100].</summary>
        [Column(TypeName = "decimal(5,2)")]
        public decimal? SavingsPercentage { get; set; }

        /// <summary>
        /// Why AmountCharged differs from a prior authorization, e.g.
        /// "SharedRideDiscount", "CoRiderCancelled", "NoShare".
        /// </summary>
        [MaxLength(100)]
        public string? PaymentAdjustmentReason { get; set; }

        /// <summary>Cash, Card, UPI, Wallet, etc.</summary>
        [MaxLength(50)]
        public string PaymentMethod { get; set; } = "Cash";

        /// <summary>Pending, Paid, Failed, Refunded.</summary>
        [MaxLength(20)]
        public string Status { get; set; } = "Pending";

        /// <summary>Reference/transaction ID from payment gateway (nullable for cash).</summary>
        [MaxLength(200)]
        public string? TransactionReference { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? PaidAt { get; set; }
    }
}
