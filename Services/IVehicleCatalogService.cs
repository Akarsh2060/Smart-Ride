using SmartRide.Models;

namespace SmartRide.Services
{
    public interface IVehicleCatalogService
    {
        int? ResolveDriverCabTypeId(DriverViewModel driver);
        string? ResolveDriverCabTypeName(DriverViewModel driver);
        bool DriverMatchesCabType(DriverViewModel driver, string? cabTypeName);
        VehicleModel? GetModel(int id);
        IReadOnlyList<VehicleModel> GetActiveModels();
        void ApplyModelToDriver(DriverViewModel driver, int vehicleModelId);
    }

    public class VehicleCatalogService : IVehicleCatalogService
    {
        private readonly ApplicationDbContext _db;

        public VehicleCatalogService(ApplicationDbContext db) => _db = db;

        public VehicleModel? GetModel(int id) =>
            _db.VehicleModels.FirstOrDefault(m => m.Id == id);

        public IReadOnlyList<VehicleModel> GetActiveModels() =>
            _db.VehicleModels
                .Where(m => m.IsActive)
                .OrderBy(m => m.Name)
                .ToList();

        public int? ResolveDriverCabTypeId(DriverViewModel driver)
        {
            if (driver.VehicleModelId.HasValue)
            {
                var model = _db.VehicleModels.FirstOrDefault(m => m.Id == driver.VehicleModelId.Value);
                if (model != null) return model.CabTypeId;
            }
            return driver.CabTypeId;
        }

        public string? ResolveDriverCabTypeName(DriverViewModel driver)
        {
            var id = ResolveDriverCabTypeId(driver);
            if (!id.HasValue) return null;
            return _db.CabTypes.FirstOrDefault(c => c.Id == id.Value)?.Name;
        }

        public bool DriverMatchesCabType(DriverViewModel driver, string? cabTypeName)
        {
            if (string.IsNullOrWhiteSpace(cabTypeName)) return false;
            var name = ResolveDriverCabTypeName(driver);
            return name != null &&
                   name.Equals(cabTypeName.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public void ApplyModelToDriver(DriverViewModel driver, int vehicleModelId)
        {
            var model = _db.VehicleModels.FirstOrDefault(m => m.Id == vehicleModelId && m.IsActive);
            if (model == null)
                throw new InvalidOperationException("Selected vehicle model is invalid or inactive.");

            driver.VehicleModelId = model.Id;
            driver.CarModel = model.Name;
            driver.VehicleModel = model.Name;
            driver.CabTypeId = model.CabTypeId;
        }
    }
}
