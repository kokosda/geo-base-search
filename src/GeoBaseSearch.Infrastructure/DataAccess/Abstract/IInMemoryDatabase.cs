namespace GeoBaseSearch.Infrastructure.DataAccess.Abstract;

public interface IInMemoryDatabase
{
	IGeoBaseImage? GeoBase { get; }
	void InitializeGeoBase(string geoBaseFilePath);
}
