using GeoBaseSearch.Domain.Locations;
using GeoBaseSearch.Infrastructure.Models;

namespace GeoBaseSearch.Infrastructure.DataAccess.Abstract;

// The geobase database as it lives in memory: a raw file image with the header parsed,
// binary searches over the raw record sections and on-demand materialization of matching location records.
public interface IGeoBaseImage
{
	HeaderModel Header { get; }

	// Finds the IP interval containing the address via binary search (O(log n)); returns null when not found.
	Location? FindLocationByIpAddress(uint ipAddress);

	// Finds the exact-match (ordinal, case-sensitive) block of records of a city via binary search over the
	// city-name-sorted index; returns an empty array when the city is absent.
	Location?[] FindLocationsByCity(string city);
}
