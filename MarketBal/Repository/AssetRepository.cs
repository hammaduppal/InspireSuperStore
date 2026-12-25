using MainModels;
using MainModels.DTOModels;
using MainModels.Models;
using MainModels.Util;
using MarketBal.Repository.Products;
using Microsoft.EntityFrameworkCore;

namespace MarketBal.Repository
{
    public class AssetRepository
    {
        private readonly ISessionService _sessionService;
        private readonly IConfiguration _config;
        private readonly DBManager _db;
        private readonly ApiMethods _api;
        private readonly OneDb _onedb;
        private readonly AttributeRepository _attrib;
        public AssetRepository(IConfiguration config, OneDb oneDb, ISessionService sessionService)
        {
            _config = config;
            _db = new DBManager(_config);
            _api = new ApiMethods();
            _sessionService = sessionService;
            _onedb = oneDb;
            _attrib = new AttributeRepository(_config,_onedb,_sessionService);
        }
        public async Task<List<ServingTableVM>> ServingTables()
        {

            return await _onedb.ServingTables.Select(x => new ServingTableVM
            {
                ServingTableId = x.ServingTableId,
                SittingCapacity = x.SittingCapacity,
                BuildingName = x.Floor.Building.BuildingName,
                FloorName = x.Floor.FloorName,
                TableName = x.TableName,

            }).ToListAsync();
        }
        public async Task<List<PaymentMethodVM>> PaymentMethods()
        {
            return await _onedb.PaymentMethods.Where(x=>x.IsActive==true).Select(x => new PaymentMethodVM
            {
                PaymentMethodId = x.PaymentMethodId,
                Name = x.Name,

            }).ToListAsync();
        }
        public async Task<List<PaymentStatusVM>> PaymentStatuses()
        {
            var allowedStatuses = new[] { "Paid", "Pending", "Partially Paid" };

            return await _onedb.PaymentStatuses
                .Where(x => x.IsActive == true && allowedStatuses.Contains(x.Name))
                .Select(x => new PaymentStatusVM
                {
                    PaymentStatusId = x.PaymentStatusId,
                    Name = x.Name
                })
                .ToListAsync();
        }
    }
}
