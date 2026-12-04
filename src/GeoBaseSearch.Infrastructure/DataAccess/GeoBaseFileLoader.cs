using System.Diagnostics;
using GeoBaseSearch.Infrastructure.DataAccess.Abstract;

namespace GeoBaseSearch.Infrastructure.DataAccess;

// Loads the geobase file completely into memory in a single thread on application start and makes it
// searchable. Only the header is parsed eagerly, which keeps the load far below the 30 ms budget;
// see GeoBaseImage for the raw-image search design.
public sealed class GeoBaseFileLoader : IGeoBaseLoader
{
	public IGeoBaseImage Load(string geoBaseFilePath)
	{
		if (string.IsNullOrWhiteSpace(geoBaseFilePath))
			throw new ArgumentNullException(nameof(geoBaseFilePath));

		var sw = Stopwatch.StartNew();

		var geoBaseImage = File.ReadAllBytes(geoBaseFilePath);
		var result = new GeoBaseImage(geoBaseImage);

		sw.Stop();
		Console.WriteLine($"Database was loaded in {sw.Elapsed.Milliseconds}ms.");

		return result;
	}
}
