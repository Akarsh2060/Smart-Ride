using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SmartRide.Models
{
    /// <summary>
    /// Records the commission due or payout owed for every completed trip.
    ///
    /// Payment method determines money flow:
    ///   Cash / DriverUPI  → passenger pays driver directly.
    ///                        Driver owes 25% commission to company.
    ///                        Status starts as "Due".
    ///   CompanyQR         → passenger pays company QR.
    ///                        Company owes driver 75% (payout).
    ///                        Status starts as "PendingPayout".
    ///
    /// When a driver's total "Due" commission reaches ₹1 000 they are blocked
    /// from accepting new rides until the balance is cleared.
    /// </summary>
    public class DriverCommission
    {
        [Key]
        public int Id { get; set; }

        public int DriverId { get; set; }

        public int TripId { get; set; }

        /// <summary>Full fare charged to the passenger.</summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal FareAmount { get; set; }

        /// <summary>
        /// How the passenger paid the driver.
        /// Allowed values: "Cash" | "DriverUPI" | "CompanyQR"
        /// </summary>
        [MaxLength(20)]
        public string PaymentMethod { get; set; } = "Cash";

        /// <summary>25% of FareAmount — always the commission rate.</summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal CommissionAmount { get; set; }

        /// <summary>
        /// 75% of FareAmount — what the driver keeps (Cash/DriverUPI)
        /// or what the company must pay back to the driver (CompanyQR).
        /// </summary>
        [Column(TypeName = "decimal(10,2)")]
        public decimal DriverPayout { get; set; }

        /// <summary>
        /// Due          — driver owes CommissionAmount to company (Cash / DriverUPI).
        /// PendingPayout — company owes DriverPayout to driver (CompanyQR).
        /// Settled      — cleared (either driver paid or company paid out).
        /// </summary>
        [MaxLength(20)]
        public string Status { get; set; } = "Due";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? SettledAt { get; set; }
    }
}
