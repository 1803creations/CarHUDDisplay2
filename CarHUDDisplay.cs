using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using GTA;
using GTA.Native;
using GTA.UI;
using Newtonsoft.Json;
using System.Collections.Generic;

namespace CarHUDDisplay
{
    public class Config
    {
        [JsonProperty("showWhenOnFoot")]
        public bool ShowWhenOnFoot { get; set; } = false;

        [JsonProperty("useMetric")]
        public bool UseMetric { get; set; } = false;

        [JsonProperty("toggleKey")]
        public Keys ToggleKey { get; set; } = Keys.F9;

        [JsonProperty("drawPanel")]
        public bool DrawPanel { get; set; } = true;

        [JsonProperty("panelPosX")]
        public float PanelPosX { get; set; } = 0.90f; // normalized (center)

        [JsonProperty("panelPosY")]
        public float PanelPosY { get; set; } = 0.38f; // normalized (center), below speed-limit sign

        [JsonProperty("panelWidth")]
        public float PanelWidth { get; set; } = 0.23f; // normalized width

        [JsonProperty("panelHeight")]
        public float PanelHeight { get; set; } = 0.25f; // normalized height (supports street wrap + spacer)

        [JsonProperty("panelBackgroundOpacity")]
        public int PanelBackgroundOpacity { get; set; } = 180;

        [JsonProperty("panelBorderOpacity")]
        public int PanelBorderOpacity { get; set; } = 220;

        [JsonProperty("panelTextScale")]
        public float PanelTextScale { get; set; } = 0.45f;

        [JsonProperty("enableFuelSystem")]
        public bool EnableFuelSystem { get; set; } = true;

        [JsonProperty("fullTankMiles")]
        public float FullTankMiles { get; set; } = 350f;

        [JsonProperty("spawnFuelMinPercent")]
        public float SpawnFuelMinPercent { get; set; } = 0.25f;

        [JsonProperty("spawnFuelMaxPercent")]
        public float SpawnFuelMaxPercent { get; set; } = 0.90f;

        [JsonProperty("spawnFullFuel")]
        public bool SpawnFullFuel { get; set; } = false;

        [JsonProperty("refuelKey")]
        public Keys RefuelKey { get; set; } = Keys.R;

        [JsonProperty("refuelControl")]
        public GTA.Control RefuelControl { get; set; } = GTA.Control.ScriptRB;

        public static string ConfigPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CarHUDDisplay.json");

        public static Config Load()
        {
            if (!File.Exists(ConfigPath))
            {
                var cfg = new Config();
                File.WriteAllText(ConfigPath, JsonConvert.SerializeObject(cfg, Formatting.Indented));
                return cfg;
            }

            var json = File.ReadAllText(ConfigPath);
            return JsonConvert.DeserializeObject<Config>(json) ?? new Config();
        }
    }

    public class CarHudDisplayScript : Script
    {
        private Config _config = null!;
        private bool _enabled = true;
        private bool _errorReported;
        private DateTime _lastUpdate = DateTime.MinValue;
        private string _cachedSpeed = string.Empty;
        private string _cachedFuel = "Fuel: 100%";
        private float _cachedFuelPercent = 1f;
        private string _cachedGear = string.Empty;
        private string _cachedHeading = string.Empty;
        private string _cachedStreetLine1 = string.Empty;
        private string _cachedStreetLine2 = string.Empty;
        private string _cachedJurisdiction = string.Empty;
        private GTA.Math.Vector3 _lastPos;
        private readonly Dictionary<int, float> _fuelByVehicle = new();
        private List<RefuelSpot> _refuelSpots = new();
        private const string RefuelFileName = "CarHUDDisplay.RefuelLocations.json";
        private bool _isRefueling;
        private DateTime _refuelStart;
        private int _refuelHandle;

        public CarHudDisplayScript()
        {
            Tick += OnTick;
            KeyDown += OnKeyDown;
            Interval = 0;
            LoadConfig();
            LoadRefuelSpots();
            CreateRefuelBlips();
            Notification.PostTicker("Car HUD Display ~g~loaded~s~ (F9 to toggle)", false, false);
        }

        private void LoadConfig()
        {
            try
            {
                _config = Config.Load();
            }
            catch (Exception ex)
            {
                Notification.PostTicker($"~r~Car HUD config error: {ex.Message}", false, true);
                _config = new Config();
            }
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == _config.ToggleKey)
            {
                _enabled = !_enabled;
                Notification.PostTicker($"Car HUD {(_enabled ? "~g~enabled" : "~o~disabled")}", false, false);
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            try
            {
                if (!_enabled || !_config.DrawPanel)
                    return;

                var player = Game.Player.Character;
                if (player == null)
                    return;

                bool inVehicle = player.IsInVehicle();
                if (!inVehicle && !_config.ShowWhenOnFoot)
                    return;

                var vehicle = player.CurrentVehicle;

                if (_config.EnableFuelSystem)
                {
                    EnsureFuelEntry(vehicle);
                    UpdateFuel(vehicle);
                    HandleRefuelInput(player, vehicle);
                }

                float speedMps = vehicle?.Speed ?? 0f;
                float displaySpeed = _config.UseMetric ? speedMps * 3.6f : speedMps * 2.23694f;
                string unit = _config.UseMetric ? "km/h" : "mph";

            // Throttle text string allocation
            if ((DateTime.UtcNow - _lastUpdate).TotalMilliseconds > 120)
            {
                    float fuelPercent = 1.0f;
                    if (_config.EnableFuelSystem && vehicle != null && _fuelByVehicle.TryGetValue(vehicle.Handle, out var f))
                        fuelPercent = f;
                    _cachedSpeed = $"Speed: {displaySpeed:0} {unit}";
                    float rangeMiles = fuelPercent * Math.Max(_config.FullTankMiles, 1f);
                    _cachedFuel = $"Fuel: {fuelPercent * 100:0}% ({rangeMiles:0} mi)";
                    _cachedFuelPercent = fuelPercent;
                    _cachedGear = vehicle != null && IsReversing(vehicle) ? "Gear: R" : "Gear: D";
                    _cachedHeading = $"Heading: {GetCompassText(player.Heading)}";
                    string streetText = GetStreetName(player);
                    SplitStreetForDisplay(streetText, out _cachedStreetLine1, out _cachedStreetLine2);
                    _cachedJurisdiction = $"JUR: {GetJurisdiction(player)}";
                    _lastUpdate = DateTime.UtcNow;
                }

                var screen = GTA.UI.Screen.Resolution;
                DrawPanel(screen);
            }
            catch (Exception ex)
            {
                if (!_errorReported)
                {
                    Notification.PostTicker($"~r~Car HUD error: {ex.Message}", false, true);
                    _errorReported = true;
                }
            }
        }

        private void DrawPanel(Size screen)
        {
            float widthPx = Clamp(_config.PanelWidth, 0.10f, 0.34f) * screen.Width;
            float enforcedHeight = Math.Max(_config.PanelHeight, 0.18f); // room for wrapped street + spacer
            float heightPx = Clamp(enforcedHeight, 0.18f, 0.34f) * screen.Height;
            float centerXpx = Clamp(_config.PanelPosX, 0.05f, 0.95f) * screen.Width;
            float centerYpx = Clamp(_config.PanelPosY, 0.05f, 0.95f) * screen.Height;
            float borderPx = Math.Max(widthPx * 0.015f, 2f);

            DrawRectNormalized(centerXpx / screen.Width,
                               centerYpx / screen.Height,
                               (widthPx + borderPx * 2) / screen.Width,
                               (heightPx + borderPx * 2) / screen.Height,
                               0, 0, 0, Clamp(_config.PanelBorderOpacity, 0, 255));

            DrawRectNormalized(centerXpx / screen.Width,
                               centerYpx / screen.Height,
                               widthPx / screen.Width,
                               heightPx / screen.Height,
                               15, 15, 15, Clamp(_config.PanelBackgroundOpacity, 0, 255));

            float textAreaWidth = widthPx * 0.70f;
            float leftXNorm = (centerXpx - textAreaWidth * 0.60f) / screen.Width;
            const int lineCount = 7; // speed, fuel, gear, heading, street1, street2, jurisdiction
            float topPaddingPx = heightPx * 0.12f;
            float bottomPaddingPx = heightPx * 0.14f;
            float firstLineYPx = (centerYpx - heightPx * 0.5f) + topPaddingPx;
            float lineStepPx = (heightPx - topPaddingPx - bottomPaddingPx) / (lineCount - 1);
            float firstLineY = (firstLineYPx - lineStepPx) / screen.Height;
            float lineStep = lineStepPx / screen.Height;
            float scale = _config.PanelTextScale;
            Color textColor = Color.FromArgb(235, 230, 230, 230);

            DrawNativeText(_cachedSpeed, leftXNorm, firstLineY, scale, textColor, center: false);
            DrawNativeText(_cachedFuel, leftXNorm, firstLineY + lineStep, scale, textColor, center: false);
            DrawFuelBar(centerXpx, centerYpx, widthPx, heightPx, _cachedFuelPercent, screen);
            DrawNativeText(_cachedGear, leftXNorm, firstLineY + lineStep * 2f, scale, textColor, center: false);
            DrawNativeText(_cachedHeading, leftXNorm, firstLineY + lineStep * 3f, scale, textColor, center: false);
            DrawNativeText(_cachedStreetLine1, leftXNorm, firstLineY + lineStep * 4f, scale, textColor, center: false);
            DrawNativeText(_cachedStreetLine2, leftXNorm, firstLineY + lineStep * 5f, scale, textColor, center: false);
            DrawNativeText(_cachedJurisdiction, leftXNorm, firstLineY + lineStep * 6f, scale, textColor, center: false);
        }

        private static void DrawRectNormalized(float centerX, float centerY, float width, float height, int r, int g, int b, int a)
        {
            Function.Call(Hash.DRAW_RECT, centerX, centerY, width, height, r, g, b, a);
        }

        private static void DrawNativeText(string text, float x, float y, float scale, Color color, bool center)
        {
            Function.Call(Hash.SET_TEXT_FONT, 0);
            Function.Call(Hash.SET_TEXT_SCALE, scale, scale);
            Function.Call(Hash.SET_TEXT_COLOUR, color.R, color.G, color.B, color.A);
            Function.Call(Hash.SET_TEXT_CENTRE, center);
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_TEXT, "STRING");
            Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, text);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_TEXT, x, y);
        }

        private static bool IsReversing(Vehicle vehicle)
        {
            var velocity = vehicle.Velocity;
            var forward = vehicle.ForwardVector;
            float dot = velocity.X * forward.X + velocity.Y * forward.Y + velocity.Z * forward.Z;
            return dot < -0.1f; // tolerance avoids flicker when stopped
        }

        private static string GetCompassText(float headingDegrees)
        {
            string[] dirs = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
            int idx = (int)Math.Round(headingDegrees / 45.0) % 8;
            return $"{dirs[idx]} {headingDegrees:000}\u00B0";
        }

        private static string GetStreetName(Ped player)
        {
            var pos = player.Position;
            string street = World.GetStreetName(pos, out string crossing);
            if (string.IsNullOrEmpty(street))
                street = crossing ?? "Unknown";
            return street;
        }

        private static void SplitStreetForDisplay(string street, out string line1, out string line2)
        {
            const int maxChars = 28;
            string safeStreet = string.IsNullOrWhiteSpace(street) ? "Unknown" : street.Trim();

            if (safeStreet.Length <= maxChars)
            {
                line1 = $"Street: {safeStreet}";
                line2 = string.Empty; // Intentional spacer line
                return;
            }

            int splitAt = safeStreet.LastIndexOf(' ', maxChars);
            if (splitAt < 10) splitAt = maxChars;

            string first = safeStreet.Substring(0, splitAt).Trim();
            string second = safeStreet.Substring(splitAt).Trim();

            line1 = $"Street: {first}";
            line2 = second;
        }

        private static string GetJurisdiction(Ped player)
        {
            try
            {
                var pos = player.Position;
                string zoneCode = Function.Call<string>(Hash.GET_NAME_OF_ZONE, pos.X, pos.Y, pos.Z);
                if (string.IsNullOrWhiteSpace(zoneCode))
                    return "Unknown";

                switch (zoneCode.ToUpperInvariant())
                {
                    case "SANDY": return "Sandy Shores";
                    case "GRAPES": return "Grapeseed";
                    case "PALETO": return "Paleto Bay";
                    case "PROCOB": return "Procopio Beach";
                    case "PALCOV": return "Paleto Cove";
                    case "PALFOR": return "Paleto Forest";
                    case "MTJOSE": return "Mount Josiah";
                    case "CHIL": return "Vinewood Hills";
                    case "CHU": return "Chumash";
                    case "GREATC": return "Great Chaparral";
                    case "DESRT": return "Grand Senora Desert";
                    case "HARMO": return "Harmony";
                    case "BRADP": return "Braddock Pass";
                    case "BRADT": return "Braddock Tunnel";
                    case "SANCHIA": return "San Chianski Mountain Range";
                    case "TONGVAH": return "Tongva Hills";
                    case "TONGVAV": return "Tongva Valley";
                    case "CMSW": return "Chiliad Mountain State Wilderness";
                    case "DAVIS": return "Davis";
                    case "DELBE": return "Del Perro Beach";
                    case "DELPE": return "Del Perro";
                    case "DELSOL": return "Del Perro";
                    case "DOWNT": return "Downtown Los Santos";
                    case "DTVINE": return "Downtown Vinewood";
                    case "EAST_V": return "East Vinewood";
                    case "EBURO": return "El Burro Heights";
                    case "GALFISH": return "Galilee";
                    case "HAWICK": return "Hawick";
                    case "MIRR": return "Mirror Park";
                    case "MORN": return "Morningwood";
                    case "MOVIE": return "Richards Majestic";
                    case "MTCHIL": return "Mount Chiliad";
                    case "MTGORDO": return "Mount Gordo";
                    case "RICHM": return "Richman";
                    case "ROCKF": return "Rockford Hills";
                    case "STRAW": return "Strawberry";
                    case "TEXTI": return "Textile City";
                    case "WVINE": return "West Vinewood";
                    case "ALAMO": return "Alamo Sea";
                    case "TATAMO": return "Tataviam Mountains";
                    case "ZANCUDO": return "Fort Zancudo";
                    case "LMESA": return "La Mesa";
                    case "RANCHO": return "Rancho";
                    case "TERMINA": return "Terminal";
                    case "ELYSIAN": return "Elysian Island";
                    case "CYPRE": return "Cypress Flats";
                    case "AIRP": return "Los Santos International Airport";
                    case "ALTA": return "Alta";
                    case "ARMYB": return "Fort Zancudo";
                    case "BANHAMC": return "Banham Canyon";
                    case "BANNING": return "Banning";
                    case "BAYTRE": return "Baytree Canyon";
                    case "BEACH": return "Vespucci Beach";
                    case "BHAMCA": return "Banham Canyon";
                    case "BURTON": return "Burton";
                    case "CALAFB": return "Calafia Bridge";
                    case "CANNY": return "Raton Canyon";
                    case "CCREAK": return "Cassidy Creek";
                    case "CHAMH": return "Chamberlain Hills";
                    case "ELGORL": return "El Gordo Lighthouse";
                    case "GALLI": return "Galileo Park";
                    case "GOLF": return "GWC and Golfing Society";
                    case "HORS": return "Vinewood Racetrack";
                    case "HUMLAB": return "Humane Labs and Research";
                    case "JAIL": return "Bolingbroke Penitentiary";
                    case "KOREAT": return "Little Seoul";
                    case "LACT": return "Land Act Reservoir";
                    case "LAGO": return "Lago Zancudo";
                    case "LDAM": return "Land Act Dam";
                    case "LEGSQU": return "Legion Square";
                    case "LOSPIER": return "Del Perro Pier";
                    case "LOSPUER": return "La Puerta";
                    case "MURRI": return "Murrieta Heights";
                    case "NCHU": return "North Chumash";
                    case "NOOSE": return "N.O.O.S.E. Headquarters";
                    case "OCEANA": return "Pacific Ocean";
                    case "PBLUFF": return "Pacific Bluffs";
                    case "PBOX": return "Pillbox Hill";
                    case "PALHIGH": return "Palomino Highlands";
                    case "PALMPOW": return "Palmer-Taylor Power Station";
                    case "RGLEN": return "Richman Glen";
                    case "SKID": return "Mission Row";
                    case "SLAB": return "Stab City";
                    case "STAD": return "Maze Bank Arena";
                    case "VCANA": return "Vespucci Canals";
                    case "VESP": return "Vespucci";
                    case "VINE": return "Vinewood";
                    case "WINDF": return "Ron Alternates Wind Farm";
                    default: return "Unknown Area";
                }
            }
            catch
            {
                return "Unknown Area";
            }
        }

        private void EnsureFuelEntry(Vehicle vehicle)
        {
            if (vehicle == null) return;
            int handle = vehicle.Handle;
            if (_fuelByVehicle.ContainsKey(handle))
                return;

            float spawnFuel = _config.SpawnFullFuel
                ? 1.0f
                : Clamp(RandomRange(_config.SpawnFuelMinPercent, _config.SpawnFuelMaxPercent), 0f, 1f);
            _fuelByVehicle[handle] = spawnFuel;
            _lastPos = vehicle.Position;
        }

        private void UpdateFuel(Vehicle vehicle)
        {
            if (vehicle == null) return;
            if (!_fuelByVehicle.ContainsKey(vehicle.Handle))
                return;

            if (_lastPos == GTA.Math.Vector3.Zero)
                _lastPos = vehicle.Position;

            float meters = vehicle.Position.DistanceTo(_lastPos);
            _lastPos = vehicle.Position;

            float miles = meters * 0.000621371f;
            float fullMiles = Math.Max(_config.FullTankMiles, 1f);
            float delta = miles / fullMiles;

            float fuel = _fuelByVehicle[vehicle.Handle];
            fuel = Clamp(fuel - delta, 0f, 1f);
            _fuelByVehicle[vehicle.Handle] = fuel;
        }

        private void HandleRefuelInput(Ped player, Vehicle vehicle)
        {
            if (vehicle == null) return;
            int handle = vehicle.Handle;

            bool keyPressed = Game.IsKeyPressed(_config.RefuelKey);
            bool controlPressed = Game.IsControlJustPressed(_config.RefuelControl);
            bool pressed = keyPressed || controlPressed;

            // If already refueling this vehicle, allow cancel or continue
            if (_isRefueling && handle == _refuelHandle)
            {
                if (pressed)
                {
                    _isRefueling = false;
                    Notification.PostTicker("~o~Refuel cancelled", false, false);
                }
                else
                {
                    AnimateRefuel(handle);
                }
                return;
            }

            if (!pressed)
                return;

            if (!IsNearRefuelSpot(player.Position))
            {
                Notification.PostTicker("~o~No pump nearby", false, false);
                return;
            }

            _isRefueling = true;
            _refuelHandle = handle;
            _refuelStart = DateTime.UtcNow;
            if (!_fuelByVehicle.ContainsKey(handle))
                _fuelByVehicle[handle] = 0f;
            Notification.PostTicker("~b~Refueling...", false, false);
        }

        private void AnimateRefuel(int handle)
        {
            if (!_fuelByVehicle.ContainsKey(handle))
                _fuelByVehicle[handle] = 0f;

            const double totalSeconds = 30.0; // slowed to ~30s for empty->full
            double elapsed = (DateTime.UtcNow - _refuelStart).TotalSeconds;
            double progress = Clamp((float)(elapsed / totalSeconds), 0f, 1f);

            // interpolate from starting fuel to full
            float startFuel = _fuelByVehicle[handle];
            float currentFuel = Clamp((float)(startFuel + (1.0 - startFuel) * progress), 0f, 1f);
            _fuelByVehicle[handle] = currentFuel;

            // Status each second
            if ((int)elapsed <= 10 && Math.Abs(elapsed - Math.Round(elapsed)) < 0.05)
            {
                Notification.PostTicker($"~b~Refueling: {(currentFuel * 100):0}%", false, false);
            }

            if (currentFuel >= 0.999f || elapsed >= totalSeconds)
            {
                _fuelByVehicle[handle] = 1f;
                _isRefueling = false;
                Notification.PostTicker("~g~Refuel complete (100%)", false, false);
            }
        }

        private bool IsNearRefuelSpot(GTA.Math.Vector3 position)
        {
            const float radius = 18f; // 3x bigger than previous 6f
            foreach (var spot in _refuelSpots)
            {
                if (position.DistanceTo(spot.Position) < radius)
                    return true;
            }
            return false;
        }

        private void LoadRefuelSpots()
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, RefuelFileName);
                if (!File.Exists(path))
                {
                    var defaults = RefuelSpot.Defaults();
                    File.WriteAllText(path, JsonConvert.SerializeObject(defaults, Formatting.Indented));
                    _refuelSpots = defaults;
                    return;
                }

                var json = File.ReadAllText(path);
                _refuelSpots = JsonConvert.DeserializeObject<List<RefuelSpot>>(json) ?? RefuelSpot.Defaults();
            }
            catch (Exception ex)
            {
                Notification.PostTicker($"~r~Fuel spots load error: {ex.Message}", false, true);
                _refuelSpots = RefuelSpot.Defaults();
            }
        }

        private void CreateRefuelBlips()
        {
            foreach (var spot in _refuelSpots)
            {
                var blip = World.CreateBlip(spot.Position);
                blip.Sprite = BlipSprite.JerryCan;
                blip.Scale = 0.7f;
                blip.Color = BlipColor.Yellow;
                blip.Name = spot.Name ?? "Fuel";
            }
        }

        private static void DrawFuelBar(float centerXpx, float centerYpx, float widthPx, float heightPx, float fuelPercent, Size screen)
        {
            float pct = Clamp(fuelPercent, 0f, 1f);
            float barHeightPx = heightPx * 0.72f;
            float barWidthPx = widthPx * 0.12f;

            // Place bar on the far right with an inset inside the panel
            float leftPx = centerXpx + widthPx * 0.34f;
            float bottomPx = centerYpx + heightPx * 0.30f;

            float fillHeight = barHeightPx * pct;
            float centerXNorm = (leftPx + barWidthPx / 2f) / screen.Width;

            // Background
            DrawRectNormalized(centerXNorm,
                               (bottomPx - barHeightPx / 2f) / screen.Height,
                               barWidthPx / screen.Width,
                               barHeightPx / screen.Height,
                               25, 25, 25, 230);

            // Fill (grow upward) with brighter green for visibility
            DrawRectNormalized(centerXNorm,
                               (bottomPx - fillHeight / 2f) / screen.Height,
                               barWidthPx / screen.Width,
                               Math.Max(fillHeight, 4f) / screen.Height,
                               0, 230, 110, 255);

            // Border as thin outline (four sides)
            float borderPx = 2f;
            float barCenterYNorm = (bottomPx - barHeightPx / 2f) / screen.Height;
            float barWidthNorm = barWidthPx / screen.Width;
            float barHeightNorm = barHeightPx / screen.Height;
            float borderWNorm = borderPx / screen.Width;
            float borderHNorm = borderPx / screen.Height;

            // Top
            DrawRectNormalized(centerXNorm,
                               (bottomPx - barHeightPx) / screen.Height + borderHNorm / 2f,
                               barWidthNorm,
                               borderHNorm,
                               0, 0, 0, 255);
            // Bottom
            DrawRectNormalized(centerXNorm,
                               bottomPx / screen.Height - borderHNorm / 2f,
                               barWidthNorm,
                               borderHNorm,
                               0, 0, 0, 255);
            // Left
            DrawRectNormalized((leftPx + borderPx / 2f) / screen.Width,
                               barCenterYNorm,
                               borderWNorm,
                               barHeightNorm,
                               0, 0, 0, 255);
            // Right
            DrawRectNormalized((leftPx + barWidthPx - borderPx / 2f) / screen.Width,
                               barCenterYNorm,
                               borderWNorm,
                               barHeightNorm,
                               0, 0, 0, 255);

            // Horizontal level markers every 10%
            for (int pctMark = 10; pctMark <= 90; pctMark += 10)
            {
                float ratio = pctMark / 100f;
                float yPx = bottomPx - (barHeightPx * ratio);

                // Dark backing stripe for contrast
                DrawRectNormalized(centerXNorm,
                                   yPx / screen.Height,
                                   (barWidthPx - borderPx * 2f) / screen.Width,
                                   3f / screen.Height,
                                   0, 0, 0, 170);

                // Bright center stripe to make the marker pop
                DrawRectNormalized(centerXNorm,
                                   yPx / screen.Height,
                                   (barWidthPx - borderPx * 2f) / screen.Width,
                                   2f / screen.Height,
                                   245, 245, 245, 220);
            }
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static float RandomRange(float min, float max)
        {
            if (max < min) (min, max) = (max, min);
            return (float)(new Random().NextDouble() * (max - min) + min);
        }
    }

    public class RefuelSpot
    {
        [JsonProperty("name")]
        public string? Name { get; set; }

        [JsonProperty("x")]
        public float X { get; set; }

        [JsonProperty("y")]
        public float Y { get; set; }

        [JsonProperty("z")]
        public float Z { get; set; }

        [JsonIgnore]
        public GTA.Math.Vector3 Position => new(X, Y, Z);

        public static List<RefuelSpot> Defaults() => new()
        {
            new RefuelSpot { Name = "Vespucci Blvd", X = -704.0f, Y = -932.0f, Z = 19.0f },
            new RefuelSpot { Name = "Strawberry Ave", X = 265.0f, Y = -1261.0f, Z = 29.0f },
            new RefuelSpot { Name = "Mirror Park", X = 1181.0f, Y = -330.0f, Z = 69.0f },
            new RefuelSpot { Name = "Route 68", X = 1209.0f, Y = 2663.0f, Z = 37.0f },
            new RefuelSpot { Name = "Sandy Shores", X = 2003.0f, Y = 3775.0f, Z = 32.0f },
            new RefuelSpot { Name = "Paleto Bay", X = -2555.0f, Y = 2334.0f, Z = 33.0f },
        };
    }
}
