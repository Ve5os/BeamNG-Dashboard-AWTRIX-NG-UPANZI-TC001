using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

internal class Program
{
    private const int UdpPort = 4444;
    private const int HttpPort = 18766;
    private const float ThrottleLearningThreshold = 0.05f;
    private const float FullFuelThreshold = 0.999f;
    private const double TelemetryTimeoutSeconds = 2.0;
    private const int DisplayFps = 30;
    private const string AppName = "beamng";

    // Мигание только полоски тахометра при приближении к отсечке.
    // Включается в пределах ±150 RPM, выключается только за пределами ±250 RPM,
    // чтобы колебания телеметрии у границы не возвращали цветную шкалу.
    private const float CutoffBlinkRangeRpm = 150f;
    private const float CutoffBlinkReleaseRangeRpm = 250f;
    private const float EngineRunningRpmThreshold = 100f;
    private const int BlinkFrameInterval = 5;
    private const int TurnSignalBlinkFrameInterval = DisplayFps / 2;
    private static int _blinkCounter;
    private static bool _blinkState;
    private static bool _cutoffBlinkActive;

    // Отдельное мигание поворотников: переключение каждые полсекунды.
    private static int _turnSignalBlinkCounter;
    private static bool _turnSignalBlinkState;
    private static bool _turnSignalsWereActive;

    private static readonly object DataLock = new();
    private static Telemetry? latestTelemetry;
    private static DateTime lastPacketTime = DateTime.MinValue;
    private static long packetCount;
    private static float learnedCutoffRpm;
    private static float previousFuel = 1.0f;
    private static bool hasPreviousFuel;
    private static string previousCarCode = "";
    private static bool hasPreviousCarCode;
    private static long vehicleGeneration;
    private static long displayVehicleGeneration;

    // Не допускаем, чтобы PUT обновления пересёкся с DELETE при закрытии.
    private static readonly SemaphoreSlim AwtrixRequestLock = new(1, 1);

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(2)
    };

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };

    private static string? _awtrixBaseUrl;
    private static int _shutdownStarted;

    // Доступен обработчику закрытия Windows, чтобы остановить фоновые PUT
    // до удаления приложения с AWTRIX.
    private static CancellationTokenSource? _applicationCts;

    private delegate bool ConsoleCtrlHandler(uint ctrlType);

    private static readonly ConsoleCtrlHandler _consoleHandler =
        HandleConsoleClose;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandler(
        ConsoleCtrlHandler handler,
        [MarshalAs(UnmanagedType.Bool)] bool add
    );

    private static bool HandleConsoleClose(uint ctrlType)
    {
        // CTRL_CLOSE_EVENT = 2
        // CTRL_LOGOFF_EVENT = 5
        // CTRL_SHUTDOWN_EVENT = 6
        if (ctrlType == 2 || ctrlType == 5 || ctrlType == 6)
        {
            // Сначала прекращаем приём телеметрии и обновление экрана,
            // чтобы фоновые PUT не создали приложение повторно после DELETE.
            try
            {
                _applicationCts?.Cancel();
            }
            catch { }

            ShutdownAwtrixSynchronously();
            return true;
        }

        return false;
    }

    private static void ShutdownAwtrixSynchronously()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
            return;

        if (string.IsNullOrWhiteSpace(_awtrixBaseUrl))
            return;

        try
        {
            SendJson(
                HttpMethod.Delete,
                $"{_awtrixBaseUrl}/api/v1/apps/{AppName}",
                null,
                CancellationToken.None
            ).GetAwaiter().GetResult();
        }
        catch
        {
            // Windows может ограничить время выполнения при закрытии.
        }
    }

    static async Task Main()
    {
        string? discoveredBaseUrl = await FindOrAskAwtrixAsync();

        if (string.IsNullOrWhiteSpace(discoveredBaseUrl))
        {
            Console.WriteLine("Адрес AWTRIX не указан. Завершение работы.");
            return;
        }

        _awtrixBaseUrl = discoveredBaseUrl;
        string baseUrl = discoveredBaseUrl;

        using var cts = new CancellationTokenSource();
        _applicationCts = cts;

        using var udp = new UdpClient(UdpPort);
        using var httpListener = new TcpListener(IPAddress.Any, HttpPort);

        if (!SetConsoleCtrlHandler(_consoleHandler, true))
        {
            Console.WriteLine(
                "Предупреждение: не удалось зарегистрировать обработчик закрытия."
            );
        }

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            Console.WriteLine("Запуск HTTP-сервера...");
            httpListener.Start();

            using var httpRegistration = cts.Token.Register(
                () => httpListener.Stop()
            );

            Console.WriteLine($"HTTP: http://127.0.0.1:{HttpPort}/telemetry");
            Console.WriteLine($"HTTP LAN: http://{GetLocalIPv4()}:{HttpPort}/telemetry");
            Console.WriteLine("Подключение к AWTRIX...");

            await SendJson(
                HttpMethod.Patch,
                baseUrl + "/api/v1/settings",
                new { autoTransition = false },
                cts.Token
            );

            await SendJson(
                HttpMethod.Put,
                baseUrl + "/api/v1/apps/pushed/" + AppName,
                BuildPayload(new Telemetry(), 0),
                cts.Token
            );

            await SendJson(
                HttpMethod.Put,
                baseUrl + "/api/v1/apps/" + AppName + "/enabled",
                true,
                cts.Token
            );

            await SendJson(
                HttpMethod.Put,
                baseUrl + "/api/v1/apps/active",
                new { name = AppName, fast = true },
                cts.Token
            );

            Console.WriteLine("AWTRIX подключён.");
            Console.WriteLine("Ожидание телеметрии BeamNG...");
            Console.WriteLine("Отсечка: обучение по максимальным оборотам при нажатом газе.");
            Console.WriteLine("Сброс отсечки: переход топлива с неполного бака на полный.");
            Console.WriteLine(
                $"Мигание полоски тахометра: включение ±{CutoffBlinkRangeRpm:0} RPM, " +
                $"выключение за пределами ±{CutoffBlinkReleaseRangeRpm:0} RPM."
            );
            Console.WriteLine($"UDP: {UdpPort}");
            Console.WriteLine($"HTTP: {HttpPort}");
            Console.WriteLine();

            var udpTask = ReceiveTelemetry(udp, cts.Token);
            var displayTask = UpdateDisplay(baseUrl, cts.Token);
            var httpTask = RunHttpServer(httpListener, cts.Token);

            await Task.WhenAll(udpTask, displayTask, httpTask);
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Завершение работы...");
        }
        catch (SocketException) when (cts.IsCancellationRequested)
        {
            Console.WriteLine("Сетевые службы остановлены.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Ошибка: {ex.Message}");
        }
        finally
        {
            // При штатном завершении удаляем приложение здесь.
            // При закрытии окна это уже сделал синхронный обработчик.
            if (Interlocked.Exchange(ref _shutdownStarted, 1) == 0)
            {
                try
                {
                    await SendJson(
                        HttpMethod.Delete,
                        baseUrl + "/api/v1/apps/" + AppName,
                        null,
                        CancellationToken.None
                    );

                    Console.WriteLine("Приборка удалена с AWTRIX.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Не удалось удалить приборку: " + ex.Message);
                }
            }

            httpListener.Stop();
            SetConsoleCtrlHandler(_consoleHandler, false);
            _applicationCts = null;
            Console.WriteLine("Сервер остановлен.");
        }
    }

    private static async Task<string?> FindOrAskAwtrixAsync()
    {
        Console.WriteLine("Поиск AWTRIX NG в локальной сети...");
        List<AwtrixDevice> devices = await DiscoverAwtrixDevicesAsync();

        if (devices.Count == 1)
        {
            AwtrixDevice device = devices[0];
            Console.WriteLine($"Найдены часы: {device.Hostname}");
            Console.WriteLine($"Адрес: http://{device.Address}:{device.Port}");
            return device.BaseUrl;
        }

        if (devices.Count > 1)
        {
            Console.WriteLine($"Найдено устройств AWTRIX: {devices.Count}");

            for (int i = 0; i < devices.Count; i++)
            {
                AwtrixDevice device = devices[i];
                Console.WriteLine(
                    $"  {i + 1}. {device.Hostname} — http://{device.Address}:{device.Port}"
                );
            }

            while (true)
            {
                Console.Write("Выбери номер часов (Enter — первые, M — ввести адрес вручную): ");
                string choice = Console.ReadLine()?.Trim() ?? "";

                if (string.IsNullOrEmpty(choice))
                    return devices[0].BaseUrl;

                if (choice.Equals("M", StringComparison.OrdinalIgnoreCase))
                    break;

                if (int.TryParse(choice, out int index) &&
                    index >= 1 && index <= devices.Count)
                {
                    return devices[index - 1].BaseUrl;
                }

                Console.WriteLine("Некорректный выбор. Введи номер из списка или M.");
            }
        }
        else
        {
            Console.WriteLine("Автоматически часы не найдены.");
        }

        while (true)
        {
            Console.Write("Введи IP или hostname часов вручную (например, 192.168.1.105): ");
            string enteredAddress = Console.ReadLine()?.Trim() ?? "";

            if (string.IsNullOrWhiteSpace(enteredAddress))
            {
                Console.WriteLine("Адрес не может быть пустым.");
                continue;
            }

            string addressForParsing = enteredAddress.Contains("://", StringComparison.Ordinal)
                ? enteredAddress
                : "http://" + enteredAddress;

            if (Uri.TryCreate(addressForParsing, UriKind.Absolute, out Uri? uri) &&
                uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(uri.Host))
            {
                return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
            }

            Console.WriteLine("Не удалось распознать адрес. Введи IP, hostname или http://адрес:порт.");
        }
    }

    private static async Task<List<AwtrixDevice>> DiscoverAwtrixDevicesAsync()
    {
        const int DiscoveryRequestPort = 4210;
        const int DiscoveryResponsePort = 4211;
        const int DiscoveryTimeoutMs = 2500;
        const string DiscoveryRequest = "FIND_AWTRIXNG";

        var found = new Dictionary<string, AwtrixDevice>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryResponsePort));

            byte[] request = Encoding.ASCII.GetBytes(DiscoveryRequest);
            await udp.SendAsync(
                request,
                request.Length,
                new IPEndPoint(IPAddress.Broadcast, DiscoveryRequestPort)
            );

            using var timeoutCts = new CancellationTokenSource(DiscoveryTimeoutMs);

            while (!timeoutCts.IsCancellationRequested)
            {
                UdpReceiveResult response;

                try
                {
                    response = await udp.ReceiveAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                string reply = Encoding.ASCII.GetString(response.Buffer).Trim('\0', ' ', '\r', '\n', '\t');
                if (string.IsNullOrWhiteSpace(reply))
                    continue;

                // Формат ответа AWTRIX NG: hostname либо hostname:port.
                string[] replyParts = reply.Split(':', 2, StringSplitOptions.TrimEntries);
                string hostname = replyParts[0];

                if (!hostname.StartsWith("awtrixng", StringComparison.OrdinalIgnoreCase))
                    continue;

                int webPort = 80;
                if (replyParts.Length > 1 &&
                    int.TryParse(replyParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPort) &&
                    parsedPort is >= 1 and <= 65535)
                {
                    webPort = parsedPort;
                }

                string key = $"{response.RemoteEndPoint.Address}:{webPort}";
                found[key] = new AwtrixDevice(hostname, response.RemoteEndPoint.Address, webPort);
            }
        }
        catch (SocketException ex)
        {
            Console.WriteLine(
                $"Не удалось выполнить сетевое обнаружение AWTRIX: {ex.Message}"
            );
        }
        catch (Exception ex)
        {
            Console.WriteLine(
                $"Ошибка автоматического поиска AWTRIX: {ex.Message}"
            );
        }

        return found.Values
            .OrderBy(device => device.Hostname, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private sealed class AwtrixDevice
    {
        public string Hostname { get; }
        public IPAddress Address { get; }
        public int Port { get; }
        public string BaseUrl => $"http://{Address}:{Port}";

        public AwtrixDevice(string hostname, IPAddress address, int port)
        {
            Hostname = hostname;
            Address = address;
            Port = port;
        }
    }

    private static async Task ReceiveTelemetry(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult result = await udp.ReceiveAsync(ct);
            byte[] data = result.Buffer;

            if (data.Length != 92 && data.Length != 96)
            {
                Console.WriteLine($"Пропущен неизвестный пакет: {data.Length} байт.");
                continue;
            }

            try
            {
                Telemetry telemetry = ParseOutGauge(data);

                lock (DataLock)
                {
                    latestTelemetry = telemetry;
                    lastPacketTime = DateTime.UtcNow;
                    packetCount++;

                    // Основной признак новой машины — бак вернулся с неполного на полный.
                    bool fuelIsFull = telemetry.Fuel >= FullFuelThreshold;
                    bool fuelWasNotFull = hasPreviousFuel && previousFuel < FullFuelThreshold;
                    bool fuelIndicatesVehicleChange = fuelIsFull && fuelWasNotFull;

                    // Дополнительный признак: изменился идентификатор машины OutGauge.
                    // Поле Car в OutGauge короткое (4 символа), поэтому сохраняем и
                    // топливный признак как основной для машин с одинаковым кодом.
                    bool carCodeAvailable = !string.IsNullOrWhiteSpace(telemetry.Car);
                    bool carCodeChanged = carCodeAvailable &&
                        hasPreviousCarCode &&
                        !string.Equals(
                            telemetry.Car,
                            previousCarCode,
                            StringComparison.OrdinalIgnoreCase
                        );

                    bool vehicleChanged = fuelIndicatesVehicleChange || carCodeChanged;

                    if (vehicleChanged)
                    {
                        learnedCutoffRpm = 0;
                        vehicleGeneration++;
                        Console.WriteLine(
                            $"Обнаружена смена машины (Car: '{telemetry.Car}', Fuel: {telemetry.Fuel:P0}). Отсечка сброшена."
                        );
                    }

                    previousFuel = telemetry.Fuel;
                    hasPreviousFuel = true;

                    if (carCodeAvailable)
                    {
                        previousCarCode = telemetry.Car;
                        hasPreviousCarCode = true;
                    }

                    // На пакете обнаружения новой машины обучение не запускаем.
                    if (!vehicleChanged &&
                        telemetry.Throttle > ThrottleLearningThreshold &&
                        telemetry.Rpm > learnedCutoffRpm &&
                        telemetry.Rpm > 0)
                    {
                        learnedCutoffRpm = telemetry.Rpm;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Ошибка разбора OutGauge: " + ex.Message);
            }
        }
    }

    private static Telemetry ParseOutGauge(byte[] data)
    {
        return new Telemetry
        {
            Time = BitConverter.ToUInt32(data, 0),
            Car = ReadText(data, 4, 4),
            Flags = BitConverter.ToUInt16(data, 8),
            Gear = data[10],
            PlayerId = data[11],
            SpeedMps = ReadFloat(data, 12),
            Rpm = ReadFloat(data, 16),
            TurboBar = ReadFloat(data, 20),
            EngineTempC = ReadFloat(data, 24),
            Fuel = ReadFloat(data, 28),
            OilPressureBar = ReadFloat(data, 32),
            OilTempC = ReadFloat(data, 36),
            DashLights = BitConverter.ToUInt32(data, 40),
            ShowLights = BitConverter.ToUInt32(data, 44),
            Throttle = ReadFloat(data, 48),
            Brake = ReadFloat(data, 52),
            Clutch = ReadFloat(data, 56),
            Display1 = ReadText(data, 60, 16),
            Display2 = ReadText(data, 76, 16),
            Id = data.Length >= 96 ? BitConverter.ToInt32(data, 92) : null,
            PacketLength = data.Length,
            RawPacketHex = Convert.ToHexString(data)
        };
    }

    private static float ReadFloat(byte[] data, int offset)
    {
        float value = BitConverter.ToSingle(data, offset);
        return float.IsFinite(value) ? value : 0;
    }

    private static string ReadText(byte[] data, int offset, int length)
    {
        return Encoding.ASCII.GetString(data, offset, length).TrimEnd('\0', ' ');
    }

    private static async Task UpdateDisplay(string baseUrl, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1000.0 / DisplayFps));
        bool receivedData = false;
        DateTime lastError = DateTime.MinValue;

        while (await timer.WaitForNextTickAsync(ct))
        {
            Telemetry? data;
            float cutoffRpm;

            lock (DataLock)
            {
                if (lastPacketTime == DateTime.MinValue ||
                    DateTime.UtcNow - lastPacketTime >= TimeSpan.FromSeconds(TelemetryTimeoutSeconds))
                {
                    learnedCutoffRpm = 0;
                }

                data = latestTelemetry;
                cutoffRpm = learnedCutoffRpm;
            }

            if (data == null)
                continue;

            try
            {
                await SendJson(
                    HttpMethod.Put,
                    baseUrl + "/api/v1/apps/pushed/" + AppName,
                    BuildPayload(data, cutoffRpm),
                    ct
                );

                if (!receivedData)
                {
                    receivedData = true;
                    Console.WriteLine("Телеметрия получена. Панель обновляется.");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (DateTime.UtcNow - lastError > TimeSpan.FromSeconds(3))
                {
                    Console.WriteLine("Ошибка отправки на AWTRIX: " + ex.Message);
                    lastError = DateTime.UtcNow;
                }
            }
        }
    }

    private static object BuildPayload(Telemetry data, float cutoffRpm)
    {
        var draw = new List<object[]>();

        // Смена машины сбрасывает состояние мигания предыдущей отсечки,
        // даже если новая отсечка успела начать обучаться до следующего кадра.
        long currentVehicleGeneration;
        lock (DataLock)
        {
            currentVehicleGeneration = vehicleGeneration;
        }

        if (displayVehicleGeneration != currentVehicleGeneration)
        {
            displayVehicleGeneration = currentVehicleGeneration;
            cutoffRpm = 0;
            _cutoffBlinkActive = false;
            _blinkCounter = 0;
            _blinkState = false;
        }

        float cutoffDistance = cutoffRpm > 0
            ? Math.Abs(data.Rpm - cutoffRpm)
            : float.MaxValue;

        // Гистерезис: включаем мигание при ±150 RPM, но не выключаем его,
        // пока обороты не выйдут за ±250 RPM.
        if (!_cutoffBlinkActive &&
            cutoffRpm > 0 &&
            cutoffDistance <= CutoffBlinkRangeRpm)
        {
            _cutoffBlinkActive = true;
            _blinkCounter = 0;
            _blinkState = false;
        }
        else if (_cutoffBlinkActive &&
                 (cutoffRpm <= 0 || cutoffDistance > CutoffBlinkReleaseRangeRpm))
        {
            _cutoffBlinkActive = false;
            _blinkCounter = 0;
            _blinkState = false;
        }

        if (_cutoffBlinkActive)
        {
            // Меняем оттенок раз в 5 кадров при обновлении 30 FPS.
            _blinkCounter++;

            if (_blinkCounter >= BlinkFrameInterval)
            {
                _blinkCounter = 0;
                _blinkState = !_blinkState;
            }

            string tachometerColor = _blinkState ? "#FF0000" : "#300000";

            // Во время отсечки все 32 пикселя верхней полосы только красные.
            draw.Add(new object[]
            {
                "rectFill", 0, 0, 32, 1, tachometerColor
            });
        }
        else
        {
            int filled = cutoffRpm > 0
                ? (int)Math.Round(Math.Clamp(data.Rpm / cutoffRpm, 0, 1) * 32)
                : 0;

            for (int x = 0; x < 32; x++)
            {
                string activeColor;

                if (x < 16)
                    activeColor = "#00FF40";
                else if (x < 23)
                    activeColor = "#FFFF00";
                else if (x < 28)
                    activeColor = "#FF8000";
                else
                    activeColor = "#FF2020";

                // Единый тёмно-красный фон на всей длине тахометра — 32 пикселя.
                string color = x < filled ? activeColor : "#300000";
                draw.Add(new object[] { "pixel", x, 0, color });
            }
        }

        // Сигналы поворота: ShowLights содержит фактически включённые лампы.
        // Бит 5 — левый поворотник, бит 6 — правый, бит 7 — общий сигнал аварийки.
        bool hazardActive = (data.ShowLights & (1u << 7)) != 0;
        bool leftTurnActive = hazardActive || (data.ShowLights & (1u << 5)) != 0;
        bool rightTurnActive = hazardActive || (data.ShowLights & (1u << 6)) != 0;
        bool anyTurnSignalActive = leftTurnActive || rightTurnActive;

        if (anyTurnSignalActive)
        {
            if (!_turnSignalsWereActive)
            {
                // При включении поворотника сразу зажигаем стрелку.
                _turnSignalBlinkCounter = 0;
                _turnSignalBlinkState = true;
            }
            else
            {
                _turnSignalBlinkCounter++;

                if (_turnSignalBlinkCounter >= TurnSignalBlinkFrameInterval)
                {
                    _turnSignalBlinkCounter = 0;
                    _turnSignalBlinkState = !_turnSignalBlinkState;
                }
            }

            _turnSignalsWereActive = true;
        }
        else
        {
            _turnSignalBlinkCounter = 0;
            _turnSignalBlinkState = false;
            _turnSignalsWereActive = false;
        }

        const string turnSignalOffColor = "#003000";
        const string turnSignalOnColor = "#80FF80";

        string leftArrowColor = leftTurnActive && _turnSignalBlinkState
            ? turnSignalOnColor
            : turnSignalOffColor;
        string rightArrowColor = rightTurnActive && _turnSignalBlinkState
            ? turnSignalOnColor
            : turnSignalOffColor;

        // Два отдельных указателя слева: < и >.
        AddTurnSignalArrow(draw, 0, pointsLeft: true, color: leftArrowColor);
        AddTurnSignalArrow(draw, 5, pointsLeft: false, color: rightArrowColor);

        // Подложка передачи показывает состояние двигателя.
        // При RPM выше порога — синяя, при заглохшем/выключенном двигателе — тёмно-серая.
        bool engineRunning = data.Rpm > EngineRunningRpmThreshold;
        string gearBackgroundColor = engineRunning ? "#004CFF" : "#303030";
        draw.Add(new object[] { "rectFill", 25, 1, 7, 7, gearBackgroundColor });

        int speed = (int)Math.Round(Math.Max(0, data.SpeedMps * 3.6f));
        speed = Math.Clamp(speed, 0, 9999);
        string speedText = speed.ToString(CultureInfo.InvariantCulture);

        // Центрируем скорость в свободной центральной зоне между стрелками и передачей.
        // Для шрифта small используем ширину символа 3 пикселя и интервал 1 пиксель.
        const int speedAreaStartX = 9;
        const int speedAreaWidth = 16;
        int speedTextWidth = speedText.Length * 4 - 1;
        int speedX = speedAreaStartX + Math.Max(0, (speedAreaWidth - speedTextWidth) / 2);

        draw.Add(new object[]
        {
            "text", speedX, 2,
            speedText,
            "#FFFFFF"
        });

        draw.Add(new object[]
        {
            "text", 27, 2,
            GetGearLabel(data.Gear),
            "#FFFFFF"
        });

        return new { font = "small", draw };
    }

    private static void AddTurnSignalArrow(
        List<object[]> draw,
        int startX,
        bool pointsLeft,
        string color)
    {
        // Стрелка 4x5 пикселей. Разворачиваем её зеркально для правого поворотника.
        int[][] leftArrowPixels =
        {
            new[] { 2, 2 },
            new[] { 1, 3 }, new[] { 2, 3 },
            new[] { 0, 4 }, new[] { 1, 4 }, new[] { 2, 4 }, new[] { 3, 4 },
            new[] { 1, 5 }, new[] { 2, 5 },
            new[] { 2, 6 }
        };

        foreach (int[] point in leftArrowPixels)
        {
            int localX = pointsLeft ? point[0] : 3 - point[0];
            draw.Add(new object[] { "pixel", startX + localX, point[1], color });
        }
    }

    private static string GetGearLabel(byte gear)
    {
        if (gear == 0) return "R";
        if (gear == 1) return "N";
        if (gear == 255) return "?";
        return (gear - 1).ToString(CultureInfo.InvariantCulture);
    }

    private static async Task RunHttpServer(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }

            _ = ProcessHttpClient(client, ct);
        }
    }

    private static async Task ProcessHttpClient(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using NetworkStream stream = client.GetStream();
                using var reader = new System.IO.StreamReader(
                    stream, Encoding.ASCII, false, 1024, true
                );

                string? requestLine = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(requestLine))
                    return;

                while (true)
                {
                    string? header = await reader.ReadLineAsync(ct);
                    if (string.IsNullOrEmpty(header))
                        break;
                }

                string[] parts = requestLine.Split(' ');
                if (parts.Length < 2)
                {
                    await SendHttpResponse(stream, 400, "Bad Request", new { error = "Bad request" });
                    return;
                }

                string method = parts[0];
                string path = parts[1].Split('?')[0];

                if (method == "OPTIONS")
                {
                    await SendHttpOptionsResponse(stream);
                    return;
                }

                if (method != "GET")
                {
                    await SendHttpResponse(stream, 405, "Method Not Allowed", new { error = "Use GET" });
                    return;
                }

                if (path != "/telemetry" && path != "/")
                {
                    await SendHttpResponse(stream, 404, "Not Found", new { error = "Endpoint not found" });
                    return;
                }

                Telemetry? data;
                DateTime receivedAt;
                long totalPackets;
                float cutoffRpm;

                lock (DataLock)
                {
                    data = latestTelemetry;
                    receivedAt = lastPacketTime;
                    totalPackets = packetCount;

                    bool hasFreshPacket = receivedAt != DateTime.MinValue &&
                        DateTime.UtcNow - receivedAt < TimeSpan.FromSeconds(TelemetryTimeoutSeconds);

                    if (!hasFreshPacket)
                        learnedCutoffRpm = 0;

                    cutoffRpm = hasFreshPacket ? learnedCutoffRpm : 0;
                }

                bool connected = receivedAt != DateTime.MinValue &&
                    DateTime.UtcNow - receivedAt < TimeSpan.FromSeconds(TelemetryTimeoutSeconds);

                if (data == null)
                {
                    await SendHttpResponse(stream, 200, "OK", new
                    {
                        connected = false,
                        packetCount = totalPackets,
                        learnedCutoffRpm = 0,
                        cutoffKnown = false,
                        message = "Waiting for BeamNG OutGauge UDP data"
                    });
                    return;
                }

                Telemetry t = data;
                var payload = new
                {
                    connected,
                    packetCount = totalPackets,
                    receivedAtUtc = receivedAt.ToString("O", CultureInfo.InvariantCulture),
                    packetAgeMs = (long)(DateTime.UtcNow - receivedAt).TotalMilliseconds,
                    packetLength = t.PacketLength,
                    rawPacketHex = t.RawPacketHex,
                    time = t.Time,
                    car = t.Car,
                    flags = t.Flags,
                    flagsDecoded = new
                    {
                        turboGauge = (t.Flags & 8192) != 0,
                        kilometers = (t.Flags & 16384) != 0,
                        barPressure = (t.Flags & 32768) != 0
                    },
                    gear = t.Gear,
                    gearLabel = GetGearLabel(t.Gear),
                    playerId = t.PlayerId,
                    speedMps = t.SpeedMps,
                    speedKmh = t.SpeedMps * 3.6f,
                    speedMph = t.SpeedMps * 2.2369363f,
                    rpm = t.Rpm,
                    learnedCutoffRpm = cutoffRpm,
                    cutoffKnown = cutoffRpm > 0,
                    rpmToCutoffPercent = cutoffRpm > 0
                        ? Math.Clamp(t.Rpm / cutoffRpm, 0, 1) * 100f
                        : 0,
                    turboBar = t.TurboBar,
                    engineTempC = t.EngineTempC,
                    fuel = t.Fuel,
                    fuelPercent = t.Fuel * 100f,
                    oilPressureBar = t.OilPressureBar,
                    oilTempC = t.OilTempC,
                    dashLights = t.DashLights,
                    showLights = t.ShowLights,
                    availableLights = DecodeLights(t.DashLights),
                    activeLights = DecodeLights(t.ShowLights),
                    throttle = t.Throttle,
                    throttlePercent = t.Throttle * 100f,
                    brake = t.Brake,
                    brakePercent = t.Brake * 100f,
                    clutch = t.Clutch,
                    clutchPercent = t.Clutch * 100f,
                    display1 = t.Display1,
                    display2 = t.Display2,
                    id = t.Id
                };

                await SendHttpResponse(stream, 200, "OK", payload);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Console.WriteLine("HTTP ошибка: " + ex.Message);
            }
        }
    }

    private static string[] DecodeLights(uint value)
    {
        var lights = new List<string>();
        AddLight(lights, value, 0, "shift");
        AddLight(lights, value, 1, "fullBeam");
        AddLight(lights, value, 2, "handbrake");
        AddLight(lights, value, 3, "pitSpeed");
        AddLight(lights, value, 4, "tractionControl");
        AddLight(lights, value, 5, "leftSignal");
        AddLight(lights, value, 6, "rightSignal");
        AddLight(lights, value, 7, "signalAny");
        AddLight(lights, value, 8, "oilWarning");
        AddLight(lights, value, 9, "batteryWarning");
        AddLight(lights, value, 10, "abs");
        AddLight(lights, value, 11, "engineWarning");
        AddLight(lights, value, 12, "rearFog");
        AddLight(lights, value, 13, "frontFog");
        AddLight(lights, value, 14, "dippedBeam");
        AddLight(lights, value, 15, "fuelWarning");
        AddLight(lights, value, 16, "sideLights");
        AddLight(lights, value, 17, "neutral");
        return lights.ToArray();
    }

    private static void AddLight(List<string> lights, uint value, int bit, string name)
    {
        if ((value & (1u << bit)) != 0)
            lights.Add(name);
    }

    private static async Task SendHttpResponse(
        NetworkStream stream,
        int statusCode,
        string statusText,
        object payload)
    {
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        byte[] bodyBytes = Encoding.UTF8.GetBytes(json);

        string headers =
            $"HTTP/1.1 {statusCode} {statusText}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Methods: GET, OPTIONS\r\n" +
            "Access-Control-Allow-Headers: *\r\n" +
            "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
            "Connection: close\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n\r\n";

        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes);
        await stream.WriteAsync(bodyBytes);
        await stream.FlushAsync();
    }

    private static async Task SendHttpOptionsResponse(NetworkStream stream)
    {
        string headers =
            "HTTP/1.1 204 No Content\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Methods: GET, OPTIONS\r\n" +
            "Access-Control-Allow-Headers: *\r\n" +
            "Connection: close\r\n" +
            "Content-Length: 0\r\n\r\n";

        byte[] bytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
    }

    private static string GetLocalIPv4()
    {
        try
        {
            return Dns.GetHostEntry(Dns.GetHostName())
                .AddressList
                .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                ?.ToString() ?? "127.0.0.1";
        }
        catch
        {
            return "127.0.0.1";
        }
    }

    private static async Task SendJson(
        HttpMethod method,
        string url,
        object? payload,
        CancellationToken ct)
    {
        // Все запросы к AWTRIX идут строго по очереди. При закрытии сначала
        // отменяются обычные запросы, затем DELETE гарантированно выполняется
        // после уже начавшегося PUT, а не одновременно с ним.
        await AwtrixRequestLock.WaitAsync(ct);
        try
        {
            string json = JsonSerializer.Serialize(payload);
            using var request = new HttpRequestMessage(method, url);

            if (payload != null)
            {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using HttpResponseMessage response = await Http.SendAsync(request, ct);
            string body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                throw new Exception($"HTTP {(int)response.StatusCode}: {body}");
        }
        finally
        {
            AwtrixRequestLock.Release();
        }
    }

    private sealed class Telemetry
    {
        public uint Time { get; set; }
        public string Car { get; set; } = "";
        public ushort Flags { get; set; }
        public byte Gear { get; set; }
        public byte PlayerId { get; set; }
        public float SpeedMps { get; set; }
        public float Rpm { get; set; }
        public float TurboBar { get; set; }
        public float EngineTempC { get; set; }
        public float Fuel { get; set; }
        public float OilPressureBar { get; set; }
        public float OilTempC { get; set; }
        public uint DashLights { get; set; }
        public uint ShowLights { get; set; }
        public float Throttle { get; set; }
        public float Brake { get; set; }
        public float Clutch { get; set; }
        public string Display1 { get; set; } = "";
        public string Display2 { get; set; } = "";
        public int? Id { get; set; }
        public int PacketLength { get; set; }
        public string RawPacketHex { get; set; } = "";
    }
}
