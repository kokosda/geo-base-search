using GeoBaseSearch.Domain.Locations;
using GeoBaseSearch.Infrastructure.DataAccess.Abstract;
using GeoBaseSearch.Infrastructure.Models;

namespace GeoBaseSearch.Infrastructure.DataAccess;

// Design note: the entire geobase file is kept resident in memory as a raw byte image and only the 60-byte
// header is parsed eagerly at startup. The IP and city binary searches run directly over the raw record
// sections using allocation-free comparisons, so loading never materializes ~500k strings up front; strings
// are materialized only for the few records a query actually matches. The whole database is still fully
// loaded into memory in a single thread on application start (the file image is the database), while the
// startup time fits well inside the 30 ms budget.
public sealed class GeoBaseImage : IGeoBaseImage
{
	private const int HEADER_SIZE = 60;
	private const int SIZE_OF_INT32 = 4;
	private const int SIZE_OF_UINT32 = 4;
	private const int SIZE_OF_UINT64 = 8;
	private const int SIZE_OF_FLOAT = 4;
	private const int IP_RANGE_RECORD_SIZE = 3 * SIZE_OF_UINT32;                                                  // 12
	private const int LOCATION_RECORD_SIZE = 8 + 12 + 12 + 24 + 32 + SIZE_OF_FLOAT + SIZE_OF_FLOAT;               // 96
	private const int CITY_FIELD_OFFSET = 8 + 12 + 12;                                                            // 32
	private const int CITY_FIELD_LENGTH = 24;

	private readonly byte[] _image;

	public HeaderModel Header { get; }

	public GeoBaseImage(byte[] geoBaseImage)
	{
		if (geoBaseImage == null)
			throw new ArgumentNullException(nameof(geoBaseImage));

		_image = geoBaseImage;
		Header = ReadHeader(geoBaseImage);
		ValidateSections(geoBaseImage.Length, Header);
	}

	// Diagnostic accessor: the city name referenced by the city-index entry at the given position,
	// materialized on demand. Also useful to verify the index ordering in tests.
	public string GetIndexedCity(int position)
	{
		return ReadString(IndexedRecordStart(position) + CITY_FIELD_OFFSET, CITY_FIELD_LENGTH);
	}

	public Location? FindLocationByIpAddress(uint ipAddress)
	{
		var records = Header.Records;

		if (records == 0)
			return null;

		// Binary search over the ip-range section, which is sorted by ip_from/ip_to.
		var start = 0;
		var end = records - 1;

		while (start < end)
		{
			var mid = (start + end) / 2;
			var recordAddress = (int)Header.OffsetRanges + mid * IP_RANGE_RECORD_SIZE;
			var ipFrom = BitConverter.ToUInt32(_image, recordAddress);
			var ipTo = BitConverter.ToUInt32(_image, recordAddress + SIZE_OF_UINT32);

			if (ipAddress < ipFrom)
				end = mid;
			else if (ipAddress > ipTo)
				start = mid + 1;
			else
			{
				start = mid;
				break;
			}
		}

		var foundAddress = (int)Header.OffsetRanges + start * IP_RANGE_RECORD_SIZE;
		var foundIpFrom = BitConverter.ToUInt32(_image, foundAddress);
		var foundIpTo = BitConverter.ToUInt32(_image, foundAddress + SIZE_OF_UINT32);

		// The candidate is only a hit when the address really falls inside its interval.
		if (ipAddress < foundIpFrom || ipAddress > foundIpTo)
			return null;

		var locationIndex = BitConverter.ToUInt32(_image, foundAddress + 2 * SIZE_OF_UINT32);

		return MaterializeLocation((int)Header.OffsetLocations + (int)locationIndex * LOCATION_RECORD_SIZE);
	}

	public Location?[] FindLocationsByCity(string city)
	{
		var records = Header.Records;

		if (records == 0)
			return Array.Empty<Location?>();

		// Binary search over the city-name-sorted index; comparison is ordinal (exact match, case sensitive)
		// and allocation-free: the query string is compared directly against the raw fixed-size city field.
		var start = 0;
		var end = records - 1;

		while (start < end)
		{
			var mid = (start + end) / 2;
			var comparisonResult = CompareCityWithIndexedField(city, mid);

			if (comparisonResult < 0)
				end = mid;
			else if (comparisonResult > 0)
				start = mid + 1;
			else
			{
				start = mid;
				break;
			}
		}

		if (CompareCityWithIndexedField(city, start) != 0)
			return Array.Empty<Location?>();

		// Records of equal city form one contiguous block in the sorted index: expand to its bounds.
		var firstPosition = start;

		for (var i = start - 1; i >= 0 && CompareCityWithIndexedField(city, i) == 0; i--)
			firstPosition = i;

		var lastPosition = start;

		for (var i = start + 1; i < records && CompareCityWithIndexedField(city, i) == 0; i++)
			lastPosition = i;

		var result = new Location?[lastPosition - firstPosition + 1];

		for (var i = 0; i < result.Length; i++)
			result[i] = MaterializeLocation(IndexedRecordStart(firstPosition + i));

		return result;
	}

	// The absolute start of the location record referenced by the city-index entry at the given position.
	// City index entries are record addresses relative to Header.offset_locations.
	private int IndexedRecordStart(int position)
	{
		var relativeAddress = BitConverter.ToInt32(_image, (int)Header.OffsetCities + position * SIZE_OF_INT32);

		return (int)Header.OffsetLocations + relativeAddress;
	}

	// Ordinal comparison between the query string and the zero-terminated city field referenced by the
	// city-index entry at the given position; avoids materializing a string per examined record.
	// Any character above U+00FF is greater than every field byte, which matches ordinal semantics.
	private int CompareCityWithIndexedField(string city, int position)
	{
		var fieldStart = IndexedRecordStart(position) + CITY_FIELD_OFFSET;
		var fieldLimit = fieldStart + CITY_FIELD_LENGTH;
		var fieldEnd = fieldStart;

		while (fieldEnd < fieldLimit && _image[fieldEnd] != 0)
			fieldEnd++;

		var fieldLength = fieldEnd - fieldStart;
		var commonLength = Math.Min(city.Length, fieldLength);

		for (var i = 0; i < commonLength; i++)
		{
			var cityChar = city[i];
			var fieldByte = _image[fieldStart + i];

			if (cityChar != fieldByte)
				return cityChar < fieldByte ? -1 : 1;
		}

		// Ordinal prefix rule: the shorter value sorts first.
		if (city.Length == fieldLength)
			return 0;

		return city.Length < fieldLength ? -1 : 1;
	}

	// Materializes a location record (5 strings + coordinates + id) for query responses only.
	private Location MaterializeLocation(int recordStart)
	{
		var result = new Location
		{
			Id = (recordStart - (int)Header.OffsetLocations) / LOCATION_RECORD_SIZE + 1,
			Country = ReadString(recordStart, 8),
			Region = ReadString(recordStart + 8, 12),
			Postal = ReadString(recordStart + 8 + 12, 12),
			City = ReadString(recordStart + 8 + 12 + 12, CITY_FIELD_LENGTH),
			Organization = ReadString(recordStart + 8 + 12 + 12 + 24, 32),
			Latitude = BitConverter.ToSingle(_image, recordStart + 8 + 12 + 12 + 24 + 32),
			Longitude = BitConverter.ToSingle(_image, recordStart + 8 + 12 + 12 + 24 + 32 + SIZE_OF_FLOAT)
		};

		return result;
	}

	// Reads a fixed-length zero-terminated byte field into a stack buffer and creates exactly one string for it.
	private string ReadString(int shift, int length)
	{
		Span<char> chars = stackalloc char[length];

		for (var i = shift; i < shift + length; i++)
		{
			if (_image[i] == 0)
			{
				chars = chars.Slice(0, i - shift);
				break;
			}

			chars[i - shift] = (char)_image[i];
		}

		var result = new string(chars);
		return result;
	}

	private static HeaderModel ReadHeader(byte[] image)
	{
		var shift = 0;

		var version = BitConverter.ToInt32(image, shift);
		shift += SIZE_OF_INT32;

		var name = ReadString(image, shift, 32);
		shift += 32;

		var timestamp = BitConverter.ToUInt64(image, shift);
		shift += SIZE_OF_UINT64;

		var records = BitConverter.ToInt32(image, shift);
		shift += SIZE_OF_INT32;

		var offsetRanges = BitConverter.ToUInt32(image, shift);
		shift += SIZE_OF_UINT32;

		var offsetCities = BitConverter.ToUInt32(image, shift);
		shift += SIZE_OF_UINT32;

		var offsetLocations = BitConverter.ToUInt32(image, shift);

		var result = new HeaderModel
		{
			Version = version,
			Name = name,
			Timestamp = timestamp,
			Records = records,
			OffsetRanges = offsetRanges,
			OffsetCities = offsetCities,
			OffsetLocations = offsetLocations
		};

		return result;
	}

	// Fails fast on a corrupted image instead of throwing index-out-of-range during a search.
	private static void ValidateSections(int imageLength, HeaderModel header)
	{
		if (imageLength < HEADER_SIZE)
			throw new FormatException($"Geobase image is too short to contain a {HEADER_SIZE} byte header.");

		if (header.Records < 0)
			throw new FormatException($"Geobase image declares a negative record count: {header.Records}.");

		var rangesEnd = (long)header.OffsetRanges + (long)header.Records * IP_RANGE_RECORD_SIZE;
		var locationsEnd = (long)header.OffsetLocations + (long)header.Records * LOCATION_RECORD_SIZE;
		var citiesEnd = (long)header.OffsetCities + (long)header.Records * SIZE_OF_INT32;

		if (rangesEnd > imageLength || locationsEnd > imageLength || citiesEnd > imageLength)
			throw new FormatException("Geobase image declares sections larger than the file: the image is corrupted.");
	}

	private static string ReadString(byte[] image, int shift, int length)
	{
		Span<char> chars = stackalloc char[length];

		for (var i = shift; i < shift + length; i++)
		{
			if (image[i] == 0)
			{
				chars = chars.Slice(0, i - shift);
				break;
			}

			chars[i - shift] = (char)image[i];
		}

		var result = new string(chars);
		return result;
	}
}
