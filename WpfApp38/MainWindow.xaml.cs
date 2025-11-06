using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SyncDemo
{
    public partial class MainWindow : Window
    {
        
        private const int FILE_MAX_PERMITS = 3;
        private const int DB_MAX_PERMITS = 4;
        private const string APP_MUTEX_NAME = "MyCompany.SyncDemo.Mutex";

        
        private readonly SemaphoreSlim _fileSemaphore = new SemaphoreSlim(FILE_MAX_PERMITS, FILE_MAX_PERMITS);
        private readonly ReaderWriterLockSlim _fileLock = new ReaderWriterLockSlim();

        private readonly SemaphoreSlim _dbSemaphore = new SemaphoreSlim(DB_MAX_PERMITS, DB_MAX_PERMITS);
        private readonly ReaderWriterLockSlim _configLock = new ReaderWriterLockSlim();

       
        private int _fileWaiting = 0;
        private int _dbWaiting = 0;

        private readonly object _fileLogLock = new object();
        private readonly object _dbLogLock = new object();

        private readonly Dictionary<string, string> _config = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string _filePath = string.Empty;

        //mutex
        private Mutex _mutex;

        public MainWindow()
        {
            InitializeComponent();
            TryAcquireSingleInstance();
            InitializeApp();
        }

        private void TryAcquireSingleInstance()
        {
            try
            {
                bool createdNew;
                _mutex = new Mutex(initiallyOwned: true, name: APP_MUTEX_NAME, createdNew: out createdNew);
                if (!createdNew)
                {
                    MessageBox.Show("Приложение уже запущено.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                    Application.Current.Shutdown();
                    return;
                }
            }
            catch (AbandonedMutexException)
            {
                
                _mutex = new Mutex(true, APP_MUTEX_NAME);
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            try { _mutex?.ReleaseMutex(); } catch {  }
            try { _mutex?.Dispose(); } catch {  }
            base.OnClosed(e);
        }

        private void InitializeApp()
        {
            
            _filePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "sync_demo.txt");
            try
            {
                if (!File.Exists(_filePath))
                {
                    File.WriteAllText(_filePath, string.Empty);
                }
            }
            catch (Exception ex)
            {
                FileLog($"[Инициализация] Ошибка при проверке файла: {ex.Message}");
            }

            //эмуляция
            _configLock.EnterWriteLock();
            try
            {
                _config["version"] = "1.0";
                _config["connectionString"] = "Server=demo;Database=demo;Trusted_Connection=True;";
            }
            finally
            {
                _configLock.ExitWriteLock();
            }

            FileLog($"[Инициализация] Семафор файла создан: {FILE_MAX_PERMITS}/{FILE_MAX_PERMITS}");
            DbLog($"[Инициализация] Семафор БД создан: {DB_MAX_PERMITS}/{DB_MAX_PERMITS}");
            UpdateFileUi();
            UpdateDbUi();
        }

        // -------- Задача 1: ФАЙЛ --------

        private async Task RunFileWriteAsync(int id, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _fileWaiting);
            long t0 = Stopwatch.GetTimestamp();

            await _fileSemaphore.WaitAsync(ct);

            Interlocked.Decrement(ref _fileWaiting);
            long waitMs = (Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency;
            FileLog($"[Задача {id}] Получено разрешение (ожидание: {waitMs} мс)");

            try
            {
                string line = $"{DateTime.Now:HH:mm:ss} | write #{id}";
                using (var writer = new StreamWriter(_filePath, true))
                {
                    await writer.WriteLineAsync(line);
                }
                FileLog($"[Задача {id}] Запись завершена");
            }
            catch (Exception ex)
            {
                FileLog($"[Задача {id}] Ошибка записи: {ex.Message}");
            }
            finally
            {
                _fileSemaphore.Release();
                UpdateFileUi();
            }
        }

        private void ClearFileSafely()
        {
            _fileLock.EnterWriteLock();
            try
            {
                File.WriteAllText(_filePath, string.Empty);
            }
            finally
            {
                _fileLock.ExitWriteLock();
            }
            FileLog("[Очистка] Файл очищен (write lock)");
        }

        private void UpdateFileUi()
        {
            Dispatcher.Invoke(() =>
            {
                FileAvailableCountText.Text = $"{_fileSemaphore.CurrentCount}/{FILE_MAX_PERMITS}";
                FileWaitingCountText.Text = _fileWaiting.ToString();
                FileLoadProgress.Value = FILE_MAX_PERMITS - _fileSemaphore.CurrentCount;
            });
        }

        private void FileLog(string message)
        {
            lock (_fileLogLock)
            {
                Dispatcher.Invoke(() =>
                {
                    FileLogList.Items.Add($"{DateTime.Now:HH:mm:ss} - {message}");
                    if (FileLogList.Items.Count > 0)
                    {
                        FileLogList.ScrollIntoView(FileLogList.Items[FileLogList.Items.Count - 1]);
                    }
                });
            }
        }

        // -------- Задача 2: БАЗА (эмуляция) --------

        private async Task RunDbConnectionAsync(int id, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _dbWaiting);
            long t0 = Stopwatch.GetTimestamp();

            await _dbSemaphore.WaitAsync(ct);

            Interlocked.Decrement(ref _dbWaiting);
            long waitMs = (Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency;
            DbLog($"[Conn {id}] Разрешение получено (ожидание: {waitMs} мс)");

            try
            {
                
                await Task.Delay(1500, ct);
                DbLog($"[Conn {id}] Работа завершена");
            }
            catch (Exception ex)
            {
                DbLog($"[Conn {id}] Ошибка: {ex.Message}");
            }
            finally
            {
                _dbSemaphore.Release();
                UpdateDbUi();
            }
        }

        private string ReadConfigValue(string key)
        {
            _configLock.EnterReadLock();
            try
            {
                return _config.TryGetValue(key, out var v) ? v : string.Empty;
            }
            finally
            {
                _configLock.ExitReadLock();
            }
        }

        private void WriteConfigValue(string key, string value)
        {
            _configLock.EnterWriteLock();
            try
            {
                _config[key] = value;
            }
            finally
            {
                _configLock.ExitWriteLock();
            }
            DbLog($"[Config] {key} = {value}");
        }

        private void UpdateDbUi()
        {
            Dispatcher.Invoke(() =>
            {
                DbAvailableCountText.Text = $"{_dbSemaphore.CurrentCount}/{DB_MAX_PERMITS}";
                DbWaitingCountText.Text = _dbWaiting.ToString();
                DbLoadProgress.Value = DB_MAX_PERMITS - _dbSemaphore.CurrentCount;
            });
        }

        private void DbLog(string message)
        {
            lock (_dbLogLock)
            {
                Dispatcher.Invoke(() =>
                {
                    DbLogList.Items.Add($"{DateTime.Now:HH:mm:ss} - {message}");
                    if (DbLogList.Items.Count > 0)
                    {
                        DbLogList.ScrollIntoView(DbLogList.Items[DbLogList.Items.Count - 1]);
                    }
                });
            }
        }

        //кнопочки

        private void StartFileWritesButton_Click(object sender, RoutedEventArgs e)
        {
            for (int i = 1; i <= 5; i++)
            {
                int id = i;
                _ = Task.Run(async () => await RunFileWriteAsync(id));
            }
            UpdateFileUi();
        }

        private void ClearFileButton_Click(object sender, RoutedEventArgs e)
        {
            ClearFileSafely();
            UpdateFileUi();
        }

        private void ClearFileLogsButton_Click(object sender, RoutedEventArgs e)
        {
            FileLogList.Items.Clear();
        }

        private void StartDbConnectionsButton_Click(object sender, RoutedEventArgs e)
        {
            for (int i = 1; i <= 5; i++)
            {
                int id = i;
                _ = Task.Run(async () => await RunDbConnectionAsync(id));
            }
            UpdateDbUi();
        }

        private void ReadConfigButton_Click(object sender, RoutedEventArgs e)
        {
            string value = ReadConfigValue("version");
            DbLog($"[Read] version = {value}");
        }

        private void WriteConfigButton_Click(object sender, RoutedEventArgs e)
        {
            WriteConfigValue("version", DateTime.Now.ToString("HH:mm:ss"));
        }

        private void ClearDbLogsButton_Click(object sender, RoutedEventArgs e)
        {
            DbLogList.Items.Clear();
        }
    }
}