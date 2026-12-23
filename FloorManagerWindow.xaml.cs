using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;

namespace Axisnetextr
{
    public partial class FloorManagerWindow : Window
    {
        public ObservableCollection<FloorItem> FloorList { get; set; }
        public bool IsConfirmed { get; private set; } = false;

        public FloorManagerWindow()
        {
            InitializeComponent();
            WorkflowUi.Apply(this);

            FloorList = new ObservableCollection<FloorItem>
            {
                new FloorItem { Name = "1F (首层)", Height = 3000 },
                new FloorItem { Name = "2F (标准层)", Height = 3000 }
            };

            foreach (var floor in FloorList)
            {
                floor.PropertyChanged += Floor_PropertyChanged;
            }

            FloorDataGrid.ItemsSource = FloorList;
            RecalculateElevations();
        }

        private void Floor_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(FloorItem.Height)) RecalculateElevations();
        }

        private void RecalculateElevations()
        {
            int currentElevation = 0;
            foreach (var floor in FloorList)
            {
                floor.BottomElevation = currentElevation;
                floor.TopElevation = currentElevation + floor.Height;
                currentElevation = floor.TopElevation;
            }
        }

        private void BtnAddFloor_Click(object sender, RoutedEventArgs e)
        {
            var newFloor = new FloorItem { Name = $"{FloorList.Count + 1}F", Height = 3000 };
            newFloor.PropertyChanged += Floor_PropertyChanged;
            FloorList.Add(newFloor);
            RecalculateElevations();
        }

        private void BtnRemoveFloor_Click(object sender, RoutedEventArgs e)
        {
            if (FloorDataGrid.SelectedItem is FloorItem selectedFloor)
            {
                selectedFloor.PropertyChanged -= Floor_PropertyChanged;
                FloorList.Remove(selectedFloor);
                RecalculateElevations();
            }
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            IsConfirmed = true;
            this.Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            IsConfirmed = false;
            this.Close();
        }
    }

    public class FloorItem : INotifyPropertyChanged
    {
        private string _name;
        public string Name { get => _name; set { _name = value; OnPropertyChanged(nameof(Name)); } }

        private int _height;
        public int Height { get => _height; set { _height = value; OnPropertyChanged(nameof(Height)); } }

        private int _bottomElevation;
        public int BottomElevation { get => _bottomElevation; set { _bottomElevation = value; OnPropertyChanged(nameof(BottomElevation)); } }

        private int _topElevation;
        public int TopElevation { get => _topElevation; set { _topElevation = value; OnPropertyChanged(nameof(TopElevation)); } }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}