using Microsoft.EntityFrameworkCore;
using ProductionApp.Models;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ProductionApp
{
    /// <summary>
    /// Строка главной таблицы изделий (включая список авторов).
    /// </summary>
    public class ProductRow
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = "";
        public DateTime ReceivedDate { get; set; }
        public string SerialNumber { get; set; } = "";
        public string Status { get; set; } = "";
        public string Authors { get; set; } = "";
    }

    public partial class MainWindow : Window
    {
        private const int ProductNameLimit = 200;
        private const int SerialNumberLimit = 100;
        private const int NotesLimit = 6000;
        private const int ServiceNameLimit = 250;
        private static readonly StringComparer ProductNames = StringComparer.Create(CultureInfo.GetCultureInfo("ru-RU"), true);

        private List<ProductRow>? _savedProducts;
        private DateTime? _dateFrom;
        private DateTime? _dateTo;
        private DatePicker? _invalidFilterDate;
        private AppDbContext? _editDb;
        private Product _product = new Product();
        private string _originalActPath = "";
        private bool _changesPending;
        private bool _validationActive;
        private bool _isLoggingOut; // выход из системы: закрываем окно без сохранения/подтверждений
        private User? _currentUser;

        // Фильтрация таблицы по названиям изделий
        private readonly HashSet<string> _selectedProductNames = new HashSet<string>();
        private List<string> _allProductNames = new List<string>();
        private bool _productFilterAllChecked = true;

        // Страница «Регистрация нового пользователя»
        private List<UserRow> _userRows = new List<UserRow>();
        private bool _loadingUsers;

        public MainWindow()
        {
            InitializeComponent();
            ProductStatus.ItemsSource = new[] { Product.DefaultStatus, "Выполнен", "Неремонтопригоден" };
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            await ConnectDatabaseAsync();
        }

        private async void RetryDatabase_Click(object sender, RoutedEventArgs e)
        {
            await ConnectDatabaseAsync();
        }

        // Выход из системы: закрываем главное окно и возвращаемся на страницу авторизации.
        private void Logout_Click(object sender, RoutedEventArgs e)
        {
            // Если есть несохранённые изменения — спрашиваем подтверждение
            if (_changesPending || !CanLeaveRegistration())
            {
                var answer = MessageBox.Show(
                    "Имеются несохранённые изменения. Всё равно выйти из системы?",
                    "Выход из системы",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (answer != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            _isLoggingOut = true;

            // Открываем страницу авторизации до закрытия текущего окна,
            // чтобы приложение не завершилось (ShutdownMode — по умолчанию OnLastWindowClose).
            var login = new LoginWindow();
            Application.Current.MainWindow = login;
            login.Show();

            // Сбрасываем сессию пользователя
            UserSession.Current = null;

            // Закрываем главное окно (логика Closing пропускается флагом _isLoggingOut).
            Close();
        }

        private async Task ConnectDatabaseAsync()
        {
            RetryDatabaseButton.Visibility = Visibility.Collapsed;
            DatabaseDetails.Visibility = Visibility.Collapsed;
            DatabaseDetails.IsExpanded = false;
            HomeStatus.Text = "Подключение к базе данных…";
            try
            {
                using var db = App.GetDbContext();
                await DatabaseStartup.InitializeAsync(db);
                LoadCurrentUser();
                RefreshProducts();
                RegisterButton.IsEnabled = true;
            }
            catch (Exception exception)
            {
                HomeStatus.Text = "Не удалось подключиться к базе. Попробуйте ещё раз.";
                DatabaseErrorText.Text = exception.GetBaseException().Message;
                DatabaseDetails.Visibility = Visibility.Visible;
                RetryDatabaseButton.Visibility = Visibility.Visible;
            }
        }

        private void LoadCurrentUser()
        {
            _currentUser = UserSession.Current;
            if (_currentUser == null)
            {
                using var db = App.GetDbContext();
                _currentUser = db.Users.Include(user => user.Role).AsNoTracking().FirstOrDefault();
            }

            if (_currentUser == null)
            {
                return;
            }

            CurrentUserFullName.Text = $"ФИО: {_currentUser.FullName}";
            CurrentUserPosition.Text = $"Должность: {_currentUser.Position}";

            bool isAdmin = _currentUser.Role != null &&
                           _currentUser.Role.Name.Equals("Администратор", StringComparison.OrdinalIgnoreCase);
            RegisterUserButton.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
            ArchiveButton.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
        }

        private void HomeModules_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // Кнопки всегда одинаковые: слева — регистрация изделия, по центру — регистрация пользователя, справа — архив
            bool compact = e.NewSize.Width < 665;
            double minHeight = compact ? 44 : 66;
            RegisterButton.MinHeight = RegisterUserButton.MinHeight = ArchiveButton.MinHeight = minHeight;
        }

        private void RegistrationFields_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            RegistrationFields.Columns = e.NewSize.Width < 665 ? 2 : 3;
        }

        private void RefreshProducts()
        {
            using var db = App.GetDbContext();
            var products = db.Products.AsNoTracking()
                .Include(p => p.HistoryEntries)
                    .ThenInclude(h => h.User)
                .ToList();

            _savedProducts = products.Select(p => new ProductRow
            {
                ProductId = p.ProductId,
                Name = p.Name,
                ReceivedDate = p.ReceivedDate,
                SerialNumber = p.SerialNumber,
                Status = p.Status,
                Authors = BuildAuthorsList(db, p)
            }).ToList();

            RebuildProductFilterNames();
            SavedProductsPanel.Visibility = Visibility.Visible;
            ApplyProductView();
        }

        // === Колонка «Кто добавил / изменял» ===
        private static string BuildAuthorsList(AppDbContext db, Product product)
        {
            var names = new List<string>();
            var seen = new HashSet<int>();

            void AddName(string? name, int id)
            {
                if (!string.IsNullOrWhiteSpace(name) && seen.Add(id))
                {
                    names.Add(name);
                }
            }

            if (product.CreatedByUserId is int creatorId)
            {
                var creator = db.Users.AsNoTracking().FirstOrDefault(u => u.Id == creatorId);
                AddName(creator?.FullName, creatorId);
            }

            foreach (var entry in product.HistoryEntries.OrderBy(h => h.ChangedAt))
            {
                AddName(entry.User?.FullName, entry.UserId);
            }

            return string.Join(", ", names);
        }

        // === Фильтрация таблицы по названиям изделий ===
        private void RebuildProductFilterNames()
        {
            var names = (_savedProducts ?? new List<ProductRow>())
                .Select(item => item.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct()
                .OrderBy(name => name, ProductNames)
                .ToList();

            _allProductNames = names;
            _selectedProductNames.IntersectWith(names);
            if (_selectedProductNames.Count == 0)
            {
                _productFilterAllChecked = true;
            }

            ProductFilterToggle.Content = _productFilterAllChecked || _selectedProductNames.Count == 0
                ? "Все"
                : $"Выбрано: {_selectedProductNames.Count}";
        }

        private void ProductFilter_DropOpened(object sender, RoutedEventArgs e)
        {
            PopulateProductFilterList();
            ProductFilterPopup.IsOpen = true;
        }

        private void ProductFilter_DropClosed(object sender, RoutedEventArgs e)
        {
            ProductFilterPopup.IsOpen = false;
        }

        private void PopulateProductFilterList()
        {
            ProductFilterList.Items.Clear();
            foreach (var name in _allProductNames)
            {
                bool isChecked = _productFilterAllChecked || _selectedProductNames.Contains(name);
                var check = new CheckBox
                {
                    Content = name,
                    IsChecked = isChecked,
                    Margin = new Thickness(2),
                    Tag = name,
                    ToolTip = name
                };
                check.Checked += ProductFilterItem_Changed;
                check.Unchecked += ProductFilterItem_Unchanged;
                ProductFilterList.Items.Add(check);
            }

            ProductFilterAll.Checked -= ProductFilterAll_Click;
            ProductFilterAll.IsChecked = _productFilterAllChecked;
            ProductFilterAll.Checked += ProductFilterAll_Click;
        }

        private void ProductFilterAll_Click(object sender, RoutedEventArgs e)
        {
            _productFilterAllChecked = ProductFilterAll.IsChecked == true;
            _selectedProductNames.Clear();

            ProductFilterToggle.Content = _productFilterAllChecked ? "Все" : "Ничего не выбрано";

            foreach (var item in ProductFilterList.Items.OfType<CheckBox>())
            {
                item.Checked -= ProductFilterItem_Changed;
                item.Unchecked -= ProductFilterItem_Unchanged;
                item.IsChecked = _productFilterAllChecked;
                item.Checked += ProductFilterItem_Changed;
                item.Unchecked += ProductFilterItem_Unchanged;
            }

            ApplyProductView();
        }

        private void ProductFilterItem_Changed(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox { Tag: string name })
            {
                _selectedProductNames.Add(name);
            }
            UpdateProductFilterSelection();
        }

        private void ProductFilterItem_Unchanged(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox { Tag: string name })
            {
                _selectedProductNames.Remove(name);
            }
            UpdateProductFilterSelection();
        }

        private void UpdateProductFilterSelection()
        {
            bool all = _allProductNames.Count > 0 &&
                       ProductFilterList.Items.OfType<CheckBox>().All(c => c.IsChecked == true);
            if (all && !_productFilterAllChecked)
            {
                _productFilterAllChecked = true;
                _selectedProductNames.Clear();
                ProductFilterAll.Checked -= ProductFilterAll_Click;
                ProductFilterAll.IsChecked = true;
                ProductFilterAll.Checked += ProductFilterAll_Click;
            }
            else if (!all)
            {
                _productFilterAllChecked = false;
                _selectedProductNames.Clear();
                foreach (var item in ProductFilterList.Items.OfType<CheckBox>())
                {
                    if (item.IsChecked == true && item.Tag is string tag)
                    {
                        _selectedProductNames.Add(tag);
                    }
                }
                ProductFilterAll.Checked -= ProductFilterAll_Click;
                ProductFilterAll.IsChecked = false;
                ProductFilterAll.Checked += ProductFilterAll_Click;
            }

            ProductFilterToggle.Content = _productFilterAllChecked ? "Все" :
                (_selectedProductNames.Count == 0 ? "Ничего не выбрано" : $"Выбрано: {_selectedProductNames.Count}");
            ApplyProductView();
        }

        private void ApplyProductView()
        {
            if (_savedProducts == null)
            {
                return;
            }

            var products = _savedProducts.Where(item =>
                (!_dateFrom.HasValue || item.ReceivedDate.Date >= _dateFrom.Value) &&
                (!_dateTo.HasValue || item.ReceivedDate.Date <= _dateTo.Value) &&
                (_productFilterAllChecked || _selectedProductNames.Contains(item.Name)));

            var sorted = SortProducts.SelectedIndex switch
            {
                1 => products.OrderBy(item => item.ReceivedDate),
                2 => products.OrderBy(item => item.Name, ProductNames),
                3 => products.OrderByDescending(item => item.Name, ProductNames),
                _ => products.OrderByDescending(item => item.ReceivedDate)
            };
            var rows = sorted.ThenByDescending(item => item.ProductId).ToList();
            SavedProducts.ItemsSource = rows;
            if (rows.Count > 0)
                HomeStatus.Text = "";
            else if (_savedProducts.Count == 0)
                HomeStatus.Text = "Изделий пока нет.";
            else
                HomeStatus.Text = "За выбранный период изделий нет.";
        }

        private void FilterDate_Invalid(object sender, DatePickerDateValidationErrorEventArgs e)
        {
            _invalidFilterDate = (DatePicker)sender;
            HomeStatus.Text = "Введите дату в формате ДД.ММ.ГГГГ.";
        }

        private void FilterDate_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_invalidFilterDate == sender)
            {
                _invalidFilterDate = null;
            }
        }

        private void ApplyFilters_Click(object sender, RoutedEventArgs e)
        {
            if (_invalidFilterDate != null)
            {
                _invalidFilterDate = null;
                HomeStatus.Text = "Проверьте даты в полях фильтра.";
                return;
            }

            DateTime? from = DateFrom.SelectedDate?.Date;
            DateTime? to = DateTo.SelectedDate?.Date;
            if (from > to)
            {
                HomeStatus.Text = "Начальная дата должна быть раньше конечной или совпадать с ней.";
                return;
            }

            _dateFrom = from;
            _dateTo = to;
            ApplyProductView();
        }

        private void ResetDates_Click(object sender, RoutedEventArgs e)
        {
            DateFrom.SelectedDate = null;
            DateTo.SelectedDate = null;
            _invalidFilterDate = null;
            _dateFrom = null;
            _dateTo = null;
            ApplyProductView();
        }

        private void SortProducts_Changed(object sender, SelectionChangedEventArgs e)
        {
            ApplyProductView();
        }

        private void Register_Click(object sender, RoutedEventArgs e)
        {
            _editDb = App.GetDbContext();
            OpenRegistration(new Product());
        }

        private async void OpenProduct_RowDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || sender is not DataGridRow row ||
                row.DataContext is not ProductRow selected || HomePage.Visibility != Visibility.Visible)
            {
                return;
            }

            // Двойной клик по строке — двойное редактирование: сначала правка ячейки прямо в таблице,
            // затем (повторный двойной клик) — открытие карточки изделия для полного изменения данных
            var cellInfo = SavedProducts.CurrentCell;
            bool editingCell = cellInfo.IsValid && cellInfo.Column != null;
            if (!editingCell)
            {
                try
                {
                    // Программный вход в режим редактирования ячейки:
                    // BeginningEdit — это событие, а метод BeginEdit() вызывается без аргументов
                    SavedProducts.Focus();
                    SavedProducts.BeginEdit();
                }
                catch
                {
                    // Ячейка не поддерживает редактирование — сразу открываем карточку
                }
            }
            else
            {
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
                SavedProducts.CommitEdit(DataGridEditingUnit.Cell, true);
                SavedProducts.CommitEdit(DataGridEditingUnit.Row, true);
                OpenProduct(selected);
            }

            e.Handled = true;
        }

        private void UsersGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || sender is not DataGrid grid ||
                grid.CurrentCell.Column == null)
            {
                return;
            }

            // Двойной клик по строке — вход в режим редактирования текущей ячейки.
            // У DataGrid нет перегрузки BeginEdit с аргументами: метод вызывается без параметров
            // и начинает редактирование текущей (CurrentCell) ячейки.
            try
            {
                grid.Focus();
                grid.BeginEdit();
                e.Handled = true;
            }
            catch
            {
                // Колонка не поддерживает редактирование
            }
        }

        private void SavedProducts_BeginningEdit(object? sender, System.Windows.Controls.DataGridBeginningEditEventArgs e)
        {
            // Колонка «Кто добавил / изменял» — только для чтения
            if (e.Column.Header as string == "Кто добавил / изменял")
            {
                e.Cancel = true;
            }
        }

        private async void SavedProducts_CellEditEnding(object? sender, System.Windows.Controls.DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction != System.Windows.Controls.DataGridEditAction.Commit ||
                e.Row.Item is not ProductRow row || e.Column.Header as string is not string header)
            {
                return;
            }

            await Dispatcher.BeginInvoke(new Action(() => SaveProductRowEdit(row, header)),
                System.Windows.Threading.DispatcherPriority.Background);
        }

        private void SaveProductRowEdit(ProductRow row, string header)
        {
            try
            {
                using var db = App.GetDbContext();
                var product = db.Products.FirstOrDefault(p => p.ProductId == row.ProductId);
                if (product == null)
                {
                    return;
                }

                string newValue = header switch
                {
                    "Название изделия" => row.Name.Trim(),
                    "Серийный номер" => row.SerialNumber.Trim(),
                    "Статус" => row.Status.Trim(),
                    _ => ""
                };

                if (header == "Дата")
                {
                    product.ReceivedDate = row.ReceivedDate;
                }
                else if (header == "Название изделия")
                {
                    if (string.IsNullOrEmpty(newValue))
                    {
                        HomeStatus.Text = "Название изделия не может быть пустым.";
                        RefreshProducts();
                        return;
                    }
                    product.Name = newValue.Length > ProductNameLimit ? newValue[..ProductNameLimit] : newValue;
                }
                else if (header == "Серийный номер")
                {
                    product.SerialNumber = newValue.Length > SerialNumberLimit ? newValue[..SerialNumberLimit] : newValue;
                }
                else if (header == "Статус")
                {
                    if (!string.IsNullOrEmpty(newValue))
                    {
                        product.Status = newValue;
                    }
                }
                else
                {
                    return;
                }

                AddHistoryEntry(db, product.ProductId);
                db.SaveChanges();
                HomeStatus.Text = "";
                RefreshProducts();
            }
            catch (Exception exception)
            {
                HomeStatus.Text = "Не удалось сохранить изменения: " + exception.GetBaseException().Message;
                RefreshProducts();
            }
        }

        private void AddHistoryEntry(AppDbContext db, int productId)
        {
            int userId = _currentUser?.Id ?? 0;
            if (userId == 0)
            {
                return;
            }

            var now = DateTime.Now;
            bool recentlyAdded = db.ProductHistories.Any(h => h.ProductId == productId &&
                                                              h.UserId == userId &&
                                                              h.ChangedAt >= now.AddMinutes(-1));
            if (!recentlyAdded)
            {
                db.ProductHistories.Add(new ProductHistory { UserId = userId, ProductId = productId, ChangedAt = now });
            }
        }

        private void SavedProducts_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && SavedProducts.SelectedItem is ProductRow selected)
            {
                OpenProduct(selected);
                e.Handled = true;
            }
        }

        private void OpenProduct(ProductRow selected)
        {
            try
            {
                _editDb = App.GetDbContext();
                var product = _editDb.Products
                    .Include(item => item.Components.OrderBy(component => component.Id))
                    .Include(item => item.ServiceWorks.OrderBy(work => work.Id))
                    .Include(item => item.HistoryEntries)
                    .AsSplitQuery()
                    .FirstOrDefault(item => item.ProductId == selected.ProductId);
                if (product != null)
                {
                    OpenRegistration(product);
                }
                else
                {
                    CloseRegistration();
                    RefreshProducts();
                }
            }
            catch (Exception exception)
            {
                CloseRegistration();
                HomeStatus.Text = "Не удалось открыть изделие. " + exception.GetBaseException().Message;
            }
        }

        private void OpenRegistration(Product product)
        {
            _product = product;
            _originalActPath = product.ActFilePath;
            ComponentsList.ItemsSource = product.Components;
            WorksList.ItemsSource = product.ServiceWorks;
            RegistrationStatus.Text = "";
            ServiceSaveStatus.Text = "";
            _validationActive = false;
            bool editing = product.ProductId != 0;
            SaveProductButton.Content = editing ? "Сохранить изменения" : "Сохранить";
            CancelProductButton.Content = editing ? "Отменить" : "Отмена";
            ProductStatus.SelectedItem = product.Status;
            RefreshFields();
            RefreshServiceSummary();
            ShowPage(RegistrationPage, "Регистрация изделия");
            RegistrationScroll.ScrollToTop();
            Dispatcher.BeginInvoke(new Action(() => NameFieldButton.Focus()),
                System.Windows.Threading.DispatcherPriority.Input);
        }

        private void ProductStatus_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_editDb != null && ProductStatus.SelectedItem is string status && _product.Status != status)
            {
                _product.Status = status;
                _changesPending = true;
            }
        }

        private void EditField_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            string title = AutomationProperties.GetName(button);
            string? field = button.Tag as string;
            FieldWindow dialog;

            if (field == "Name")
                dialog = new FieldWindow(title, ProductNameLimit, _product.Name);
            else if (field == "Serial")
                dialog = new FieldWindow(title, SerialNumberLimit, _product.SerialNumber);
            else if (field == "Date")
                dialog = new FieldWindow(title, 0, date: _product.ReceivedDate);
            else if (field == "Malfunction")
                dialog = new FieldWindow(title, NotesLimit, _product.MalfunctionDesc, multiline: true, actPath: _product.ActFilePath);
            else if (field == "Inspection")
                dialog = new FieldWindow(title, NotesLimit, _product.ExternalInspection, multiline: true);
            else
                dialog = new FieldWindow(title, NotesLimit, _product.FaultDetection, multiline: true);

            if (!ShowEditor(dialog))
            {
                return;
            }

            if (field == "Name")
                _product.Name = dialog.Value;
            else if (field == "Serial")
                _product.SerialNumber = dialog.Value;
            else if (field == "Date")
                _product.ReceivedDate = dialog.Date.GetValueOrDefault();
            else if (field == "Malfunction")
            {
                _product.MalfunctionDesc = dialog.Value;
                _product.ActFilePath = dialog.ActPath;
            }
            else if (field == "Inspection")
                _product.ExternalInspection = dialog.Value;
            else
                _product.FaultDetection = dialog.Value;

            _changesPending = true;
            RegistrationStatus.Text = "";
            RefreshFields();
        }

        private bool ShowEditor(FieldWindow dialog)
        {
            dialog.Owner = this;
            dialog.Width = Math.Min(dialog.Width, ActualWidth);
            return dialog.ShowDialog() == true;
        }

        private void RefreshFields()
        {
            SetFieldPreview(NameFieldButton, NamePreview, _product.Name);
            SetFieldPreview(SerialFieldButton, SerialPreview, _product.SerialNumber);
            string date = _product.ReceivedDate == DateTime.MinValue
                ? ""
                : _product.ReceivedDate.ToString("dd.MM.yyyy");
            SetFieldPreview(DateFieldButton, DatePreview, date);
            string malfunction = _product.MalfunctionDesc;
            if (_product.ActFilePath.Length > 0)
            {
                string attachment = string.IsNullOrWhiteSpace(_product.MalfunctionDesc) ? "Акт" : "Текст и акт";
                malfunction = attachment + " · " + Path.GetFileName(_product.ActFilePath);
            }
            SetFieldPreview(MalfunctionFieldButton, MalfunctionPreview, malfunction, "Текст или акт");
            SetFieldPreview(InspectionFieldButton, InspectionPreview, _product.ExternalInspection);
            SetFieldPreview(DiagnosticsFieldButton, DiagnosticsPreview, _product.FaultDetection);
            if (_validationActive)
            {
                MarkInvalid(NameFieldButton, string.IsNullOrWhiteSpace(_product.Name));
                MarkInvalid(SerialFieldButton, string.IsNullOrWhiteSpace(_product.SerialNumber));
                MarkInvalid(DateFieldButton, _product.ReceivedDate == DateTime.MinValue);
                MarkInvalid(MalfunctionFieldButton,
                    string.IsNullOrWhiteSpace(_product.MalfunctionDesc) && _product.ActFilePath.Length == 0);
            }
        }

        private static void MarkInvalid(Button button, bool invalid)
        {
            if (invalid)
            {
                button.SetResourceReference(BackgroundProperty, "ErrorSurface");
                button.SetResourceReference(BorderBrushProperty, "ErrorText");
            }
        }

        private static void SetFieldPreview(Button button, TextBlock preview, string value, string emptyText = "Не заполнено")
        {
            bool empty = string.IsNullOrWhiteSpace(value);
            preview.Text = empty ? emptyText : value.ReplaceLineEndings(" ");
            button.SetResourceReference(BackgroundProperty, empty ? "EmptyFieldSurface" : "Surface");
            button.SetResourceReference(BorderBrushProperty, empty ? "EmptyFieldOutline" : "Outline");
        }

        private void RefreshServiceSummary()
        {
            ServiceButton.ToolTip = _product.Components.Count + _product.ServiceWorks.Count > 0
                ? $"Компоненты ({_product.Components.Count}), работы ({_product.ServiceWorks.Count})"
                : null;
        }

        private void SaveProduct_Click(object sender, RoutedEventArgs e)
        {
            if (_editDb == null)
            {
                return;
            }

            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(_product.Name))
                missing.Add("название");
            if (string.IsNullOrWhiteSpace(_product.SerialNumber))
                missing.Add("серийный номер");
            if (_product.ReceivedDate == DateTime.MinValue)
                missing.Add("дату поступления");
            if (missing.Count > 0)
            {
                _validationActive = true;
                RefreshFields();
                ShowPage(RegistrationPage, "Регистрация изделия");
                RegistrationStatus.Text = $"Пожалуйста, заполните: {string.Join(", ", missing)}.";
                if (string.IsNullOrWhiteSpace(_product.Name))
                    NameFieldButton.Focus();
                else if (string.IsNullOrWhiteSpace(_product.SerialNumber))
                    SerialFieldButton.Focus();
                else
                    DateFieldButton.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(_product.MalfunctionDesc) && _product.ActFilePath.Length == 0)
            {
                _validationActive = true;
                RefreshFields();
                ShowPage(RegistrationPage, "Регистрация изделия");
                RegistrationStatus.Text = "Введите описание со слов заказчика или приложите акт неисправности.";
                MalfunctionFieldButton.Focus();
                return;
            }

            try
            {
                if (_product.ActFilePath.Length > 0 && _product.ActFilePath != _originalActPath)
                {
                    string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "ProductionApp", "Acts", Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(folder);
                    string copy = Path.Combine(folder, Path.GetFileName(_product.ActFilePath));
                    File.Copy(_product.ActFilePath, copy);
                    _product.ActFilePath = copy;
                    _originalActPath = copy;
                }

                if (_editDb.Entry(_product).State == EntityState.Detached)
                {
                    _editDb.Products.Add(_product);
                }

                // Кто добавил / исправил изделие — автор и запись в историю
                int? currentUserId = UserSession.Current?.Id ?? _currentUser?.Id;
                if (currentUserId is int userId)
                {
                    if (_product.CreatedByUserId == null || _product.CreatedByUserId == 0)
                    {
                        _product.CreatedByUserId = userId;
                    }

                    var now = DateTime.Now;
                    bool alreadyLogged = _product.HistoryEntries.Any(h => h.UserId == userId &&
                        (now - h.ChangedAt).TotalMinutes < 1);
                    if (!alreadyLogged)
                    {
                        _product.HistoryEntries.Add(new ProductHistory
                        {
                            UserId = userId,
                            ChangedAt = now
                        });
                    }
                }

                _editDb.SaveChanges();
            }
            catch (Exception exception)
            {
                var status = ServicePage.Visibility == Visibility.Visible ? ServiceSaveStatus : RegistrationStatus;
                status.Text = "Не удалось сохранить изделие. " + exception.GetBaseException().Message;
                return;
            }

            CloseRegistration();
            ShowPage(HomePage, "Главная");
            try
            {
                RefreshProducts();
            }
            catch (Exception exception)
            {
                HomeStatus.Text = "Не удалось обновить таблицу. " + exception.GetBaseException().Message;
            }
        }

        private void Service_Click(object sender, RoutedEventArgs e)
        {
            ServiceSaveStatus.Text = "";
            string name = string.IsNullOrWhiteSpace(_product.Name) ? "Новое изделие" : _product.Name;
            string serial = string.IsNullOrWhiteSpace(_product.SerialNumber) ? "—" : _product.SerialNumber;
            ServiceProduct.Text = $"Изделие: {name}   ·   СН: {serial}";
            ServiceProduct.ToolTip = ServiceProduct.Text;
            ShowPage(ServicePage, "Сервисные работы");
            AddComponentButton.Focus();
        }

        private void AddComponent_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new FieldWindow("Добавить компонент", ServiceNameLimit, requireText: true);
            if (ShowEditor(dialog))
            {
                var component = new ProductComponent { Name = dialog.Value };
                _product.Components.Add(component);
                ComponentsList.SelectedItem = component;
                ComponentsList.ScrollIntoView(component);
                _changesPending = true;
            }
        }

        private void AddWork_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new FieldWindow("Добавить работу", ServiceNameLimit, requireText: true);
            if (ShowEditor(dialog))
            {
                var work = new ProductServiceWork { Name = dialog.Value };
                _product.ServiceWorks.Add(work);
                WorksList.SelectedItem = work;
                WorksList.ScrollIntoView(work);
                _changesPending = true;
            }
        }

        private void RemoveComponent_Click(object sender, RoutedEventArgs e)
        {
            if (ComponentsList.SelectedItem is ProductComponent component)
            {
                _product.Components.Remove(component);
                _changesPending = true;
            }
        }

        private void RemoveWork_Click(object sender, RoutedEventArgs e)
        {
            if (WorksList.SelectedItem is ProductServiceWork work)
            {
                _product.ServiceWorks.Remove(work);
                _changesPending = true;
            }
        }

        private void ServiceSelection_Changed(object sender, SelectionChangedEventArgs e)
        {
            RemoveComponentButton.IsEnabled = ComponentsList.SelectedItem != null;
            RemoveWorkButton.IsEnabled = WorksList.SelectedItem != null;
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            RefreshServiceSummary();
            ShowPage(RegistrationPage, "Регистрация изделия");
            ServiceButton.Focus();
        }

        private void CancelRegistration_Click(object sender, RoutedEventArgs e)
        {
            if (CanLeaveRegistration())
            {
                CloseRegistration();
                ShowPage(HomePage, "Главная");
                RegisterButton.Focus();
            }
        }

        private bool CanLeaveRegistration()
        {
            return !_changesPending || MessageBox.Show(this, "Выйти без сохранения изменений?",
                "Регистрация изделия", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        private void CloseRegistration()
        {
            _editDb?.Dispose();
            _editDb = null;
            _changesPending = false;
            _validationActive = false;
        }

        private void ShowPage(FrameworkElement page, string title)
        {
            HomePage.Visibility = page == HomePage ? Visibility.Visible : Visibility.Collapsed;
            RegistrationPage.Visibility = page == RegistrationPage ? Visibility.Visible : Visibility.Collapsed;
            ServicePage.Visibility = page == ServicePage ? Visibility.Visible : Visibility.Collapsed;
            UsersPage.Visibility = page == UsersPage ? Visibility.Visible : Visibility.Collapsed;
            ArchivePage.Visibility = page == ArchivePage ? Visibility.Visible : Visibility.Collapsed;
            PageTitle.Text = title;
            ServiceProduct.Visibility = page == ServicePage ? Visibility.Visible : Visibility.Collapsed;
            BackButton.Visibility = page == ServicePage ? Visibility.Visible : Visibility.Collapsed;
            BackButton.Content = "К регистрации";
        }

        // === Страница «Регистрация нового пользователя» ===
        private void RegisterUser_Click(object sender, RoutedEventArgs e)
        {
            LoadUsers();
            ShowPage(UsersPage, "Регистрация нового пользователя");
        }

        private void BackFromUsers_Click(object sender, RoutedEventArgs e)
        {
            SaveUsersChanges();
            ShowPage(HomePage, "Главная");
            RefreshProducts();
        }

        private void Archive_Click(object sender, RoutedEventArgs e)
        {
            ShowPage(ArchivePage, "Работа с архивом");
        }

        private void BackFromArchive_Click(object sender, RoutedEventArgs e)
        {
            ShowPage(HomePage, "Главная");
            RefreshProducts();
        }

        private void LoadUsers()
        {
            _loadingUsers = true;
            try
            {
                // Отписываемся от старых строк, чтобы изменения не сохранялись повторно
                foreach (var row in _userRows)
                {
                    row.PropertyChanged -= UserRow_PropertyChanged;
                }

                using var db = App.GetDbContext();
                var roles = db.Roles.AsNoTracking().OrderBy(r => r.Id).ToList();
                var users = db.Users.AsNoTracking().Include(u => u.Role).OrderBy(u => u.FullName).ToList();

                _userRows = users.Select(u => new UserRow
                {
                    Id = u.Id,
                    FullName = u.FullName,
                    Username = u.Username,
                    Position = u.Position,
                    Password = DatabaseStartup.TryDecryptPassword(u.PasswordHash),
                    Status = UserRow.StatusToText(u.Status),
                    Role = roles.FirstOrDefault(r => r.Id == (u.Role?.Id ?? u.RoleId)) ?? new Role(),
                    AllRoles = roles
                }).ToList();

                foreach (var row in _userRows)
                {
                    row.PropertyChanged += UserRow_PropertyChanged;
                }

                UsersGrid.ItemsSource = _userRows;
                UsersStatus.Text = "";
            }
            catch (Exception exception)
            {
                UsersStatus.Text = "Не удалось загрузить список пользователей. " +
                                   exception.GetBaseException().Message;
            }
            finally
            {
                _loadingUsers = false;
            }
        }

        private void UserRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_loadingUsers || sender is not UserRow row || row.Id == 0)
            {
                return;
            }

            try
            {
                using var db = App.GetDbContext();
                var user = db.Users.FirstOrDefault(u => u.Id == row.Id);
                if (user == null)
                {
                    return;
                }

                if (e.PropertyName == nameof(UserRow.Status))
                {
                    user.Status = UserRow.TextToStatus(row.Status);
                }
                else if (e.PropertyName == nameof(UserRow.Role) && row.Role != null && row.Role.Id != 0)
                {
                    user.RoleId = row.Role.Id;
                }
                else if (e.PropertyName == nameof(UserRow.FullName) && !string.IsNullOrWhiteSpace(row.FullName))
                {
                    user.FullName = row.FullName.Trim();
                }
                else if (e.PropertyName == nameof(UserRow.Username) && !string.IsNullOrWhiteSpace(row.Username))
                {
                    user.Username = row.Username.Trim();
                }
                else if (e.PropertyName == nameof(UserRow.Position))
                {
                    user.Position = row.Position?.Trim() ?? "";
                }
                else if (e.PropertyName == nameof(UserRow.Password) && !string.IsNullOrEmpty(row.Password))
                {
                    user.PasswordHash = DatabaseStartup.EncryptPassword(row.Password);
                }

                db.SaveChanges();
                UsersStatus.Text = "Изменения сохранены.";

                // Если изменили данные текущего вошедшего пользователя —
                // обновляем ФИО и должность в шапке окна.
                RefreshHeaderForUser(row.Id);
            }
            catch (Exception exception)
            {
                UsersStatus.Text = "Не удалось сохранить изменения: " + exception.GetBaseException().Message;
            }
        }

        private void SaveUsersChanges()
        {
            UsersGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            UsersGrid.CommitEdit(DataGridEditingUnit.Row, true);
        }

        private void UsersGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction != DataGridEditAction.Commit || e.Row.Item is not UserRow row)
            {
                return;
            }

            // Сохраняем правку после завершения редактирования ячейки
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UsersGrid.CommitEdit(DataGridEditingUnit.Row, true);
                UserRow_PropertyChanged(row, new PropertyChangedEventArgs(CellPropertyByColumn(e.Column.Header as string)));
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private static string? CellPropertyByColumn(string? header) => header switch
        {
            "Имя (ФИО)" => nameof(UserRow.FullName),
            "ФИО пользователя" => nameof(UserRow.FullName),
            "Логин" => nameof(UserRow.Username),
            "Пароль" => nameof(UserRow.Password),
            "Должность" => nameof(UserRow.Position),
            _ => null
        };

        /// <summary>
        /// Обновляет ФИО и должность в шапке окна, если редактировался текущий пользователь.
        /// </summary>
        private void RefreshHeaderForUser(int userId)
        {
            if (_currentUser == null || _currentUser.Id != userId)
            {
                return;
            }

            try
            {
                using var db = App.GetDbContext();
                var fresh = db.Users.Include(u => u.Role).AsNoTracking().FirstOrDefault(u => u.Id == userId);
                if (fresh == null)
                {
                    return;
                }

                _currentUser = fresh;
                UserSession.Current = fresh; // свойство object — обновляем сессию без ссылки на Models
                CurrentUserFullName.Text = $"ФИО: {fresh.FullName}";
                CurrentUserPosition.Text = $"Должность: {fresh.Position}";
            }
            catch
            {
                // Если не удалось перечитать данные — оставляем прежние значения в шапке
            }
        }

        private void AddUser_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new AddUserWindow { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                LoadUsers();
                UsersStatus.Text = "Пользователь добавлен.";
            }
        }

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            // При выходе из системы окно закрываем сразу: страница авторизации уже открыта,
            // сохранения и подтверждения не требуются (они обработаны в Logout_Click).
            if (_isLoggingOut)
            {
                return;
            }

            if (UsersPage.Visibility == Visibility.Visible)
            {
                SaveUsersChanges();
            }
            if (CanLeaveRegistration())
            {
                CloseRegistration();
            }
            else
            {
                e.Cancel = true;
            }
        }
    }
}