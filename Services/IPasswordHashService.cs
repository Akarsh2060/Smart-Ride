namespace SmartRide.Services
{
    public interface IPasswordHashService
    {
        string Hash(string plainText);
        bool Verify(string submitted, string stored);
        bool IsBCryptHash(string stored);
    }
}
