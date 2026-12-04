using System;
using System.Globalization;
using System.Linq;
using GeoBaseSearch.Infrastructure.DataAccess;
using GeoBaseSearch.Infrastructure.DataAccess.Abstract;
using GeoBaseSearch.Infrastructure.Locations;
using Moq;
using NUnit.Framework;

namespace GeoBaseSearch.Infrastructure.Tests.Locations;

[TestFixture]
public sealed class LocationInMemoryRepositoryTests
{
	private LocationInMemoryRepository? _locationInMemoryRepository;
	private Mock<IInMemoryDatabase>? _inMemoryDatabaseMock;

	[SetUp]
	public void SetUp()
	{
		_inMemoryDatabaseMock = new Mock<IInMemoryDatabase>();
		_locationInMemoryRepository = new LocationInMemoryRepository(_inMemoryDatabaseMock.Object);
	}

	// Builds a minimal valid geobase image in memory: header + IP ranges + location records + city index.
	// Location records are parallel to ipRecords (record i is referenced by range i), the city index is
	// written in ordinal city order exactly like the generator of the real geobase.dat does.
	private static GeoBaseImage BuildImage((uint IpFrom, uint IpTo, string City)[] ipRecords)
	{
		var records = ipRecords.Length;
		var offsetRanges = 60;
		var offsetLocations = offsetRanges + records * 12;
		var offsetCities = offsetLocations + records * 96;
		var image = new byte[offsetCities + records * 4];

		// Header.
		BitConverter.TryWriteBytes(image.AsSpan(0), 1);
		WriteFixedString(image, 4, 32, "test");
		BitConverter.TryWriteBytes(image.AsSpan(36), 1487167858UL);
		BitConverter.TryWriteBytes(image.AsSpan(44), records);
		BitConverter.TryWriteBytes(image.AsSpan(48), (uint)offsetRanges);
		BitConverter.TryWriteBytes(image.AsSpan(52), (uint)offsetCities);
		BitConverter.TryWriteBytes(image.AsSpan(56), (uint)offsetLocations);

		for (var i = 0; i < records; i++)
		{
			var rangeAddress = offsetRanges + i * 12;
			BitConverter.TryWriteBytes(image.AsSpan(rangeAddress), ipRecords[i].IpFrom);
			BitConverter.TryWriteBytes(image.AsSpan(rangeAddress + 4), ipRecords[i].IpTo);
			BitConverter.TryWriteBytes(image.AsSpan(rangeAddress + 8), (uint)i);

			var locationAddress = offsetLocations + i * 96;
			WriteFixedString(image, locationAddress, 8, "cou_X");
			WriteFixedString(image, locationAddress + 8, 12, "reg_Y");
			WriteFixedString(image, locationAddress + 20, 12, "pos_Z");
			WriteFixedString(image, locationAddress + 32, 24, ipRecords[i].City);
			WriteFixedString(image, locationAddress + 56, 32, "org_W");
			// Coordinates are left at zero.
		}

		var cityOrder = Enumerable.Range(0, records).OrderBy(i => ipRecords[i].City, StringComparer.Ordinal).ToArray();

		for (var position = 0; position < records; position++)
			BitConverter.TryWriteBytes(image.AsSpan(offsetCities + position * 4), cityOrder[position] * 96);

		return new GeoBaseImage(image);
	}

	private static void WriteFixedString(byte[] image, int address, int length, string value)
	{
		Assert.That(value.Length, Is.LessThanOrEqualTo(length), "Test value does not fit the fixed-size field.");

		for (var i = 0; i < value.Length; i++)
			image[address + i] = (byte)value[i];
	}

	private static (uint IpFrom, uint IpTo, string City)[] GetIpRecords()
	{
		// Ascending IP intervals with one record each; the city name marks the record identity.
		var starts = new[] { 10U, 50U, 60U, 80U, 2000U, 900000U };

		return starts.Select(start => (IpFrom: start, IpTo: start + 10, City: "city" + start.ToString(CultureInfo.InvariantCulture))).ToArray();
	}

	[TestCase(65U, "city60", TestName = "When IP address presented in the list, then return location found. 65")]
	[TestCase(10U, "city10", TestName = "When IP address presented in the list, then return location found. 10")]
	[TestCase(900000U, "city900000", TestName = "When IP address presented in the list, then return location found. 900000")]
	[TestCase(900010U, "city900000", TestName = "When IP address presented in the list, then return location found. 900010")]
	[TestCase(2010U, "city2000", TestName = "When IP address presented in the list, then return location found. 2010")]
	public void GetLocationByIpAddress_WhenIpAddressPresentedInTheList_ReturnsLocationFound(uint ipAddress, string expectedCity)
	{
		// Arrange
		_inMemoryDatabaseMock?.Setup(id => id.GeoBase).Returns(BuildImage(GetIpRecords()));

		// Act
		var result = _locationInMemoryRepository?.GetLocationByIpAddress(ipAddress).Result;

		// Assert
		Assert.IsNotNull(result);
		Assert.AreEqual(expectedCity, result?.City);
		Assert.AreEqual("cou_X", result?.Country);
	}

	[TestCase(3U, TestName = "When IP address is not presented in the list, then return null. 3")]
	[TestCase(2011U, TestName = "When IP address is not presented in the list, then return null. 2011")]
	[TestCase(900011U, TestName = "When IP address is not presented in the list, then return null. 900011")]
	[TestCase(899999U, TestName = "When IP address is not presented in the list, then return null. 899999")]
	public void GetLocationByIpAddress_WhenIpAddressIsNotPresentedInTheList_ReturnsNull(uint ipAddress)
	{
		// Arrange
		_inMemoryDatabaseMock?.Setup(id => id.GeoBase).Returns(BuildImage(GetIpRecords()));

		// Act
		var result = _locationInMemoryRepository?.GetLocationByIpAddress(ipAddress).Result;

		// Assert
		Assert.IsNull(result);
	}

	private static (uint IpFrom, uint IpTo, string City)[] GetCityRecords()
	{
		var cities = new[]
		{
			"Antwerp",
			"Vans",
			"Vans",
			"Vancouver",
			"Vancouver",
			"Vancouver",
			"Vancouver",
			"Vancouver",
			"Vats-lav",
			"Vats-lav",
			"Vats-lav"
		};

		return cities.Select((city, index) => ((uint)(100 + index * 100), (uint)(150 + index * 100), city)).ToArray();
	}

	[TestCase("Vancouver", 5, TestName = "When city is presented in the list, then return collection of locations. Vancouver")]
	[TestCase("Antwerp", 1, TestName = "When city is presented in the list, then return collection of locations. Antwerp")]
	[TestCase("Vats-lav", 3, TestName = "When city is presented in the list, then return collection of locations. Vats-lav")]
	public void GetLocationsByCity_WhenCityIsPresentedInTheList_ReturnsCollectionOfLocations(string city, int expectedCollectionLength)
	{
		// Arrange
		_inMemoryDatabaseMock?.Setup(id => id.GeoBase).Returns(BuildImage(GetCityRecords()));

		// Act
		var result = _locationInMemoryRepository?.GetLocationsByCity(city).Result;

		// Assert
		Assert.IsNotNull(result);
		Assert.That(result?.Length, Is.EqualTo(expectedCollectionLength));

		foreach (var location in result ?? Array.Empty<Domain.Locations.Location>())
		{
			Assert.IsNotNull(location);
			Assert.AreEqual(city, location?.City);
		}
	}

	[TestCase("Vats", TestName = "When city is not presented in the list, then return an empty collection of locations. Vats")]
	[TestCase("Ant", TestName = "When city is not presented in the list, then return an empty collection of locations. Ant")]
	[TestCase("Van", TestName = "When city is not presented in the list, then return an empty collection of locations. Van")]
	[TestCase("antwerp", TestName = "When city differs in case, then return an empty collection of locations. antwerp")]
	public void GetLocationsByCity_WhenCityIsNotPresentedInTheList_ReturnsEmptyCollectionOfLocations(string city)
	{
		// Arrange
		_inMemoryDatabaseMock?.Setup(id => id.GeoBase).Returns(BuildImage(GetCityRecords()));

		// Act
		var result = _locationInMemoryRepository?.GetLocationsByCity(city).Result;

		// Assert
		Assert.IsNotNull(result);
		Assert.That(result?.Length, Is.EqualTo(0));
	}

	[TestCase("", TestName = "When city is empty, then ArgumentNullException is thrown.")]
	[TestCase("   ", TestName = "When city is whitespace, then ArgumentNullException is thrown.")]
	public void GetLocationsByCity_WhenCityIsBlank_ThrowsArgumentNullException(string city)
	{
		// Arrange
		_inMemoryDatabaseMock?.Setup(id => id.GeoBase).Returns(BuildImage(GetCityRecords()));

		// Act / Assert
		Assert.That(() => _locationInMemoryRepository?.GetLocationsByCity(city), Throws.InstanceOf<ArgumentNullException>());
	}

	[TestCase(TestName = "When geobase is not initialized, then IP search returns null and city search returns empty.")]
	public void Queries_WhenGeoBaseIsNotInitialized_ReturnEmptyResults()
	{
		// Arrange
		_inMemoryDatabaseMock?.Setup(id => id.GeoBase).Returns((IGeoBaseImage?)null);

		// Act / Assert
		Assert.IsNull(_locationInMemoryRepository?.GetLocationByIpAddress(42).Result);
		Assert.IsEmpty(_locationInMemoryRepository?.GetLocationsByCity("Antwerp").Result);
	}
}
