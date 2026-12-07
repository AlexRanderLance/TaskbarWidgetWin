using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TaskbarWidget.App.Data
{
    public sealed class WeatherClient
    {
        // 北京的经纬度：天气查询和日出日落计算（SunSchedule）共用
        internal const double BeijingLatitude = 39.9042;
        internal const double BeijingLongitude = 116.4074;

        private readonly HttpClient _http;

        public WeatherClient()
        {
            var handler = new HttpClientHandler
            {
                // Open-Meteo's gzip stream is not accepted by .NET Framework's decoder;
                // request an identity response instead.
                AutomaticDecompression = DecompressionMethods.None,
                UseProxy = false
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("TaskbarWidget/1.0");
            _http.DefaultRequestHeaders.AcceptEncoding.ParseAdd("identity");
        }

        public async Task<WeatherSnapshot> GetBeijingAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            var forecastUrl = "https://api.open-meteo.com/v1/forecast" +
                              "?latitude=" + BeijingLatitude.ToString(CultureInfo.InvariantCulture) +
                              "&longitude=" + BeijingLongitude.ToString(CultureInfo.InvariantCulture) +
                              "&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,precipitation,weather_code,wind_speed_10m" +
                              "&hourly=temperature_2m,weather_code,precipitation_probability" +
                              "&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset" +
                              "&timezone=Asia%2FShanghai&forecast_days=6";

            var ensembleUrl = "https://ensemble-api.open-meteo.com/v1/ensemble" +
                              "?latitude=" + BeijingLatitude.ToString(CultureInfo.InvariantCulture) +
                              "&longitude=" + BeijingLongitude.ToString(CultureInfo.InvariantCulture) +
                              "&hourly=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m,precipitation_probability,precipitation" +
                              "&forecast_days=6&timezone=Asia%2FShanghai&models=icon_seamless";

            var airUrl = "https://air-quality-api.open-meteo.com/v1/air-quality" +
                         "?latitude=" + BeijingLatitude.ToString(CultureInfo.InvariantCulture) +
                         "&longitude=" + BeijingLongitude.ToString(CultureInfo.InvariantCulture) +
                         "&current=us_aqi,pm2_5&timezone=Asia%2FShanghai";

            var airTask = TryGetJsonAsync(airUrl, cancellationToken);

            JObject forecast;
            var usedEnsemble = false;
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(8));
                    forecast = await GetJsonAsync(forecastUrl, cts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("weather forecast fallback: " + ex.Message);
                usedEnsemble = true;
                forecast = await GetJsonAsync(ensembleUrl, cancellationToken).ConfigureAwait(false);
            }

            var air = await airTask.ConfigureAwait(false);
            var snapshot = new WeatherSnapshot
            {
                City = "北京",
                UpdatedAt = DateTime.Now
            };

            if (usedEnsemble)
            {
                ApplyEnsemble(forecast, snapshot);
            }
            else
            {
                ApplyForecast(forecast, snapshot);
            }

            ApplyAirQuality(air, snapshot);
            return snapshot;
        }

        private static void ApplyForecast(JObject forecast, WeatherSnapshot snapshot)
        {
            var current = forecast["current"] as JObject;
            if (current != null)
            {
                snapshot.Temp = Number(current, "temperature_2m");
                snapshot.FeelsLike = Number(current, "apparent_temperature");
                snapshot.Humidity = (int)Math.Round(Number(current, "relative_humidity_2m"));
                snapshot.WindSpeed = Number(current, "wind_speed_10m");
                snapshot.WeatherCode = (int)Math.Round(Number(current, "weather_code"));
                snapshot.Text = WeatherCodes.Describe(snapshot.WeatherCode);
                snapshot.IsDay = Number(current, "is_day") >= 0.5;
            }

            var hourly = forecast["hourly"] as JObject;
            if (hourly != null)
            {
                var hourlyTimes = ArrayOfStrings(hourly, "time");
                var temps = ArrayOf(hourly, "temperature_2m");
                var codes = ArrayOf(hourly, "weather_code");
                var probs = ArrayOf(hourly, "precipitation_probability");

                var now = DateTime.Now;
                var startIndex = 0;
                for (var i = 0; i < hourlyTimes.Count; i++)
                {
                    if (DateTime.TryParse(hourlyTimes[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out var hour) &&
                        hour >= new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0))
                    {
                        startIndex = i;
                        break;
                    }
                }

                for (var i = startIndex; i < hourlyTimes.Count && snapshot.Hourly.Count < 12; i++)
                {
                    snapshot.Hourly.Add(new HourlyWeather
                    {
                        Time = ShortTime(hourlyTimes[i]),
                        Temp = At(temps, i),
                        Code = (int)Math.Round(At(codes, i)),
                        PrecipProb = (int)Math.Round(At(probs, i))
                    });

                    if (snapshot.PrecipProb == 0 && i == startIndex)
                    {
                        snapshot.PrecipProb = (int)Math.Round(At(probs, i));
                    }
                }
            }

            var daily = forecast["daily"] as JObject;
            if (daily == null)
            {
                return;
            }

            var dates = ArrayOfStrings(daily, "time");
            var dailyCodes = ArrayOf(daily, "weather_code");
            var max = ArrayOf(daily, "temperature_2m_max");
            var min = ArrayOf(daily, "temperature_2m_min");
            var sunrise = ArrayOfStrings(daily, "sunrise");
            var sunset = ArrayOfStrings(daily, "sunset");

            for (var i = 0; i < dates.Count && snapshot.Daily.Count < 6; i++)
            {
                snapshot.Daily.Add(new DailyWeather
                {
                    Date = dates[i],
                    Weekday = DayLabel(dates[i], i),
                    Code = (int)Math.Round(At(dailyCodes, i)),
                    Max = At(max, i),
                    Min = At(min, i)
                });
            }

            if (sunrise.Count > 0)
            {
                snapshot.Sunrise = ShortTime(sunrise[0]);
            }

            if (sunset.Count > 0)
            {
                snapshot.Sunset = ShortTime(sunset[0]);
            }
        }

        private static void ApplyEnsemble(JObject forecast, WeatherSnapshot snapshot)
        {
            var hourly = forecast["hourly"] as JObject;
            if (hourly == null)
            {
                return;
            }

            var times = ArrayOfStrings(hourly, "time");
            var temps = ArrayOf(hourly, "temperature_2m");
            var humidity = ArrayOf(hourly, "relative_humidity_2m");
            var feels = ArrayOf(hourly, "apparent_temperature");
            var codes = ArrayOf(hourly, "weather_code");
            var winds = ArrayOf(hourly, "wind_speed_10m");
            var probs = ArrayOf(hourly, "precipitation_probability");

            var now = DateTime.Now;
            var currentIndex = 0;
            for (var i = 0; i < times.Count; i++)
            {
                if (DateTime.TryParse(times[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out var hour))
                {
                    if (hour <= now)
                    {
                        currentIndex = i;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            snapshot.Temp = At(temps, currentIndex);
            snapshot.FeelsLike = At(feels, currentIndex);
            snapshot.Humidity = (int)Math.Round(At(humidity, currentIndex));
            snapshot.WindSpeed = At(winds, currentIndex);
            snapshot.WeatherCode = (int)Math.Round(At(codes, currentIndex));
            snapshot.Text = WeatherCodes.Describe(snapshot.WeatherCode);
            snapshot.IsDay = now.Hour >= 7 && now.Hour < 17;
            snapshot.PrecipProb = (int)Math.Round(At(probs, currentIndex));

            for (var i = currentIndex; i < times.Count && snapshot.Hourly.Count < 12; i++)
            {
                snapshot.Hourly.Add(new HourlyWeather
                {
                    Time = ShortTime(times[i]),
                    Temp = At(temps, i),
                    Code = (int)Math.Round(At(codes, i)),
                    PrecipProb = (int)Math.Round(At(probs, i))
                });
            }

            var days = new List<string>();
            foreach (var time in times)
            {
                if (time.Length >= 10)
                {
                    var date = time.Substring(0, 10);
                    if (days.Count == 0 || days[days.Count - 1] != date)
                    {
                        days.Add(date);
                    }
                }
            }

            for (var dayIndex = 0; dayIndex < days.Count && snapshot.Daily.Count < 6; dayIndex++)
            {
                var date = days[dayIndex];
                double dayMax = double.MinValue;
                double dayMin = double.MaxValue;
                var dayCode = 0;
                var hasCode = false;
                var hasValue = false;

                for (var i = 0; i < times.Count; i++)
                {
                    if (!times[i].StartsWith(date, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var temp = At(temps, i);
                    if (!hasValue || temp > dayMax) dayMax = temp;
                    if (!hasValue || temp < dayMin) dayMin = temp;
                    if (times[i].Length >= 13 && times[i].Substring(11, 2) == "12")
                    {
                        dayCode = (int)Math.Round(At(codes, i));
                        hasCode = true;
                    }

                    hasValue = true;
                }

                if (!hasValue)
                {
                    continue;
                }

                snapshot.Daily.Add(new DailyWeather
                {
                    Date = date,
                    Weekday = DayLabel(date, dayIndex),
                    Code = hasCode ? dayCode : (int)Math.Round(At(codes, currentIndex)),
                    Max = dayMax,
                    Min = dayMin
                });
            }
        }

        private static void ApplyAirQuality(JObject air, WeatherSnapshot snapshot)
        {
            var airCurrent = air?["current"] as JObject;
            if (airCurrent == null)
            {
                return;
            }

            snapshot.Aqi = (int)Math.Round(Number(airCurrent, "us_aqi"));
            snapshot.Pm25 = Number(airCurrent, "pm2_5");
            snapshot.AqiText = WeatherCodes.AqiText(snapshot.Aqi);
        }

        private async Task<JObject> TryGetJsonAsync(string url, CancellationToken cancellationToken)
        {
            try
            {
                return await GetJsonAsync(url, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppPaths.Log("weather request: " + ex.Message);
                return null;
            }
        }

        private async Task<JObject> GetJsonAsync(string url, CancellationToken cancellationToken)
        {
            using (var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return JObject.Parse(json);
            }
        }

        private static List<double> ArrayOf(JToken parent, string name)
        {
            var values = new List<double>();
            var array = parent?[name] as JArray;
            if (array == null)
            {
                return values;
            }

            foreach (var item in array)
            {
                if (item.Type == JTokenType.Float || item.Type == JTokenType.Integer)
                {
                    values.Add(item.Value<double>());
                }
                else
                {
                    values.Add(0);
                }
            }

            return values;
        }

        private static List<string> ArrayOfStrings(JToken parent, string name)
        {
            var values = new List<string>();
            var array = parent?[name] as JArray;
            if (array == null)
            {
                return values;
            }

            foreach (var item in array)
            {
                values.Add(item.Type == JTokenType.String ? item.Value<string>() : string.Empty);
            }

            return values;
        }

        private static double At(List<double> values, int index)
        {
            return index >= 0 && index < values.Count ? values[index] : 0;
        }

        private static double Number(JToken element, string name)
        {
            var value = element?[name];
            if (value == null || value.Type == JTokenType.Null)
            {
                return 0;
            }

            if (value.Type == JTokenType.Float || value.Type == JTokenType.Integer)
            {
                return value.Value<double>();
            }

            return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0;
        }

        private static string ShortTime(string iso)
        {
            if (string.IsNullOrEmpty(iso))
            {
                return string.Empty;
            }

            var t = iso.Length >= 16 ? iso.Substring(11, 5) : iso;
            return t;
        }

        private static string DayLabel(string date, int index)
        {
            if (index == 0)
            {
                return "今天";
            }

            if (index == 1)
            {
                return "明天";
            }

            if (DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                return parsed.ToString("M月d日", CultureInfo.GetCultureInfo("zh-CN"));
            }

            return date;
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}
