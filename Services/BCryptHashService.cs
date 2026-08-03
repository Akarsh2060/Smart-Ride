namespace SmartRide.Services
{
    public class BCryptHashService : IPasswordHashService
    {
        public string Hash(string plainText)
            => BCrypt.Net.BCrypt.HashPassword(plainText, workFactor: 12);

        public bool IsBCryptHash(string stored)
            => stored != null &&
               (stored.StartsWith("$2a$") || stored.StartsWith("$2b$") || stored.StartsWith("$2y$"));

        public bool Verify(string submitted, string stored)
        {
            if (string.IsNullOrEmpty(stored)) return false;
            if (IsBCryptHash(stored))
            {
                try { return BCrypt.Net.BCrypt.Verify(submitted, stored); }
                catch { return false; }
            }
            return submitted == stored;
        }
    }
}
