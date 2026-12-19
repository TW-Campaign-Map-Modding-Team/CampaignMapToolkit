using System;
using System.Windows;
using CAIME.Windows;
using CAIME.ViewModels;
using CAIME.Validators;
using System.Collections.Generic;

namespace CAIME.Controls
{
    public class ActionsControlViewModel : BaseViewModel
    {
        private const int INVALID_SWATCH_VALUE = -1;

        private LayerType   _layerType;
        private int         _swatchValue;

        protected Project   _project;

        public ActionsControlViewModel()
        {
            _swatchValue = INVALID_SWATCH_VALUE;

            AppStateContext.Instance.PropertyChanged += (sender, e) =>
            {
                if (e.PropertyName == nameof(AppStateContext.IsDatabaseStepEnabled))
                {
                    OnPropertyChanged(nameof(IsValidateEnabled));
                }
            };
        }

        /// <summary>
        /// Whether the active layer can be validated: the layers whose validators compare the map
        /// against the database wait for it, as the Validate menu does.
        /// </summary>
        public bool IsValidateEnabled => ValidatesAgainstDatabase(_layerType) == false || AppStateContext.Instance.IsDatabaseStepEnabled;

        public void Initialise(Project project)
        {
            _project = project;
        }

        public void ActiveSwatchChanged(LayerType layerType, int value)
        {
            _layerType = layerType;
            _swatchValue = value;
            OnPropertyChanged(nameof(IsValidateEnabled));
        }

        public void RenameSwatch()
        {
            if (_swatchValue == INVALID_SWATCH_VALUE)
            {
                MessageBox.Show("This swatch cannot be renamed. Please, select another swatch under Swatches menu.");
                return;
            }

            var oldSwatchName = string.Empty;

            switch (_layerType)
            {
                case LayerType.GroundTypes:
                    oldSwatchName = _project.MapHexFile.GetGroundTypeName(_swatchValue);
                    break;
                case LayerType.Attritions:
                    oldSwatchName = _project.MapHexFile.GetAttritionName(_swatchValue);
                    break;
                case LayerType.Climates:
                    oldSwatchName = _project.MapHexFile.GetClimateName(_swatchValue);
                    break;
                case LayerType.Regions:
                    oldSwatchName = _project.MapHexFile.GetRegionName(_swatchValue);
                    break;
                case LayerType.AreasOfInterest:
                    oldSwatchName = _project.MapHexFile.GetAreaOfInterestName(_swatchValue);
                    break;
            }
            
            var renameSwatchViewModel = new RenameSwatchViewModel(_layerType, _project.MapHexEditor, oldSwatchName);
            var renameSwatchWindow = new RenameSwatchWindow(renameSwatchViewModel)
            {
                Owner = Application.Current.MainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };

            renameSwatchWindow.Show();
        }

        public void CreateNewSwatch()
        {
            var createSwatchViewModel = new CreateSwatchViewModel(_layerType, _project.MapHexEditor);
            var createSwatchWindow = new CreateNewSwatchWindow(createSwatchViewModel)
            {
                Owner = Application.Current.MainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };

            createSwatchWindow.Show();
        }

        public void RemoveSwatch()
        {
            var swatchToDeleteName = string.Empty;

            switch (_layerType)
            {
                case LayerType.GroundTypes:
                    swatchToDeleteName = _project.MapHexFile.GetGroundTypeName(_swatchValue);
                    break;
                case LayerType.Attritions:
                    swatchToDeleteName = _project.MapHexFile.GetAttritionName(_swatchValue);
                    break;
                case LayerType.Climates:
                    swatchToDeleteName = _project.MapHexFile.GetClimateName(_swatchValue);
                    break;
                case LayerType.Regions:
                    swatchToDeleteName = _project.MapHexFile.GetRegionName(_swatchValue);
                    break;
                case LayerType.AreasOfInterest:
                    swatchToDeleteName = _project.MapHexFile.GetAreaOfInterestName(_swatchValue);
                    break;
            }

            if (_swatchValue == INVALID_SWATCH_VALUE)
            {
                MessageBox.Show("This swatch cannot be deleted. Please, select another swatch under Swatches menu.");
                return;
            }

            var result = MessageBox.Show(Application.Current.MainWindow, $"Do you want to remove {swatchToDeleteName}?", "Remove swatch", MessageBoxButton.YesNo);
            if (result == MessageBoxResult.Yes)
            {
                var didDelete = false;

                switch (_layerType)
                {
                    case LayerType.GroundTypes:
                        didDelete = _project.MapHexEditor.DeleteGroundType(swatchToDeleteName);
                        break;
                    case LayerType.Attritions:
                        didDelete = _project.MapHexEditor.DeleteAttrition(swatchToDeleteName);
                        break;
                    case LayerType.Climates:
                        didDelete = _project.MapHexEditor.DeleteClimate(swatchToDeleteName);
                        break;
                    case LayerType.Regions:
                        didDelete = _project.MapHexEditor.DeleteRegion(swatchToDeleteName);
                        break;
                    case LayerType.AreasOfInterest:
                        didDelete = _project.MapHexEditor.DeleteAreaOfInterest(swatchToDeleteName);
                        break;
                }

                if (didDelete)
                {
                    LoggerViewModel.Log($"Successfully deleted {swatchToDeleteName}.", LogLevel.Info);
                }
            }
        }

        public void ChangeSwatchColour()
        {
            if (_swatchValue == INVALID_SWATCH_VALUE)
            {
                MessageBox.Show("This swatch is not suitable for this action. Please, select another swatch.");
                return;
            }

            int oldColour = 0;

            switch (_layerType)
            {
                case LayerType.GroundTypes:
                    oldColour = _project.MapHexEditor.ColourTable.GetTerrainColour((sbyte)_swatchValue);
                    break;
                case LayerType.Attritions:
                    oldColour = _project.MapHexEditor.ColourTable.GetAttritionColour((sbyte)_swatchValue);
                    break;
                case LayerType.Climates:
                    oldColour = _project.MapHexEditor.ColourTable.GetClimateColour((sbyte)_swatchValue);
                    break;
                case LayerType.Regions:
                    oldColour = _project.MapHexEditor.ColourTable.GetRegionColour(_swatchValue);
                    break;
                case LayerType.AreasOfInterest:
                    oldColour = _project.MapHexEditor.ColourTable.GetAreaOfInterestColour((sbyte)_swatchValue);
                    break;
            }

            var viewModel = new ChangeSwatchColourViewModel(_layerType, _project.MapHexEditor, _swatchValue, oldColour);
            var changeColourWindow = new ChangeSwatchColourWindow(viewModel)
            {
                Owner = Application.Current.MainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };

            changeColourWindow.Show();
        }

        public void Validate()
        {
            if (IsValidateEnabled == false)
            {
                return;
            }

            switch (_layerType)
            {
                case LayerType.Regions:
                    ShowValidationResult("Regions", RegionsValidator.Validate(_project));
                    break;
                case LayerType.Attritions:
                    ShowValidationResult("Attritions", AttritionsValidator.Validate(_project));
                    break;
                case LayerType.Climates:
                    ShowValidationResult("Climates", ClimatesValidator.Validate(_project));
                    break;
                case LayerType.GroundTypes:
                    ShowValidationResult("Ground Types", GroundTypesValidator.Validate(_project));
                    break;
                case LayerType.Roads:
                    ShowValidationResult("Roads", RoadsValidator.Validate(_project));
                    break;
                case LayerType.Rivers:
                    ShowValidationResult("Rivers", RiversValidator.Validate(_project));
                    break;
                case LayerType.Bridges:
                    ShowValidationResult("Bridges", BridgesValidator.Validate(_project));
                    break;
                case LayerType.Beaches:
                    ShowValidationResult("Beaches", BeachesValidator.Validate(_project));
                    break;
                case LayerType.TownSlots:
                    ShowValidationResult("Town Slots", TownSlotsValidator.Validate(_project));
                    break;
                case LayerType.Impassable:
                    ShowValidationResult("Impassable", ImpassableValidator.Validate(_project));
                    break;
                case LayerType.TownSprawl:
                    ShowValidationResult("Town Sprawl", SprawlValidator.Validate(_project));
                    break;
                default:
                    MessageBox.Show("This layer has no validation available.");
                    break;
            }
        }

        // The layers whose validators read the database.
        private static bool ValidatesAgainstDatabase(LayerType layerType)
        {
            return layerType == LayerType.Regions
                || layerType == LayerType.Attritions
                || layerType == LayerType.Climates
                || layerType == LayerType.GroundTypes;
        }

        private static void ShowValidationResult(string layerName, bool isSuccess)
        {
            if (isSuccess)
            {
                MessageBox.Show($"No issues have been found during {layerName} layer validation.", "Validation completed");
            }
            else
            {
                MessageBox.Show($"Validating {layerName} layer failed. See output logs for details.", "Validation completed");
            }
        }
    }
}
