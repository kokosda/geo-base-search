using GeoBaseSearch.Infrastructure.DataAccess.Abstract;

namespace GeoBaseSearch.Infrastructure.DataAccess.Abstract;

public interface IGeoBaseLoader
{
	IGeoBaseImage Load(string geoBaseFilePath);
}
