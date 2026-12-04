namespace GeoBaseSearch.Infrastructure.Models;

// Value type on purpose: the startup load materializes one location per database record (100k).
// Keeping locations out of the heap removes 100k object allocations from the load path and helps
// fit the 30 ms loading budget; they are stored inline inside the owning IpAddressIntervalModel.
public readonly struct LocationModel
{
	// Required: a struct with field initializers must declare a constructor explicitly (CS8983).
	public LocationModel()
	{
	}

	public int Id { get; init; }
	public string Country { get; init; } = string.Empty;
	public string Region { get; init; } = string.Empty;
	public string Postal { get; init; } = string.Empty;
	public string City { get; init; } = string.Empty;
	public string Organization { get; init; } = string.Empty;
	public float Longitude { get; init; }
	public float Latitude { get; init; }
}