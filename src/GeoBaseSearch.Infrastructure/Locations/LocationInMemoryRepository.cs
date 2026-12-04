using GeoBaseSearch.Domain.Locations;
using GeoBaseSearch.Infrastructure.DataAccess.Abstract;

namespace GeoBaseSearch.Infrastructure.Locations;

// Thin repository over the in-memory geobase image: the binary searches and result materialization
// live in GeoBaseImage, close to the raw data layout they depend on.
public sealed class LocationInMemoryRepository : ILocationRepository
{
	private readonly IInMemoryDatabase _inMemoryDatabase;

	public LocationInMemoryRepository(IInMemoryDatabase inMemoryDatabase)
	{
		_inMemoryDatabase = inMemoryDatabase ?? throw new ArgumentNullException(nameof(inMemoryDatabase));
	}

	public Task<Location?> GetLocationByIpAddress(uint ipAddress)
	{
		var result = _inMemoryDatabase.GeoBase?.FindLocationByIpAddress(ipAddress);
		return Task.FromResult(result);
	}

	public Task<Location?[]> GetLocationsByCity(string city)
	{
		if (string.IsNullOrWhiteSpace(city))
			throw new ArgumentNullException(nameof(city));

		var geoBase = _inMemoryDatabase.GeoBase;

		if (geoBase is null)
			return Task.FromResult(Array.Empty<Location?>());

		var result = geoBase.FindLocationsByCity(city);
		return Task.FromResult(result);
	}
}
