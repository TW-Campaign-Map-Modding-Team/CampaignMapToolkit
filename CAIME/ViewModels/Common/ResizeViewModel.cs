namespace CAIME
{
    class ResizeViewModel : BaseViewModel
    {
        private readonly ProjectManager _projectManager;
        private readonly uint           _oldWidth;
        private readonly uint           _oldHeight;

        private string _padLeft     = "0";
        private string _padRight    = "0";
        private string _padTop      = "0";
        private string _padBottom   = "0";

        public ResizeViewModel(ProjectManager projectManager)
        {
            _projectManager = projectManager;
            _oldWidth       = projectManager.Project.MapWidth;
            _oldHeight      = projectManager.Project.MapHeight;
        }

        public string OldWidth  => _oldWidth.ToString();

        public string OldHeight => _oldHeight.ToString();

        public string NewWidth  => TryGetPadding(out var padding) ? padding.NewWidth(_oldWidth).ToString() : "?";

        public string NewHeight => TryGetPadding(out var padding) ? padding.NewHeight(_oldHeight).ToString() : "?";

        public string NewPadLeft
        {
            get => _padLeft;
            set => SetPad(ref _padLeft, value);
        }

        public string NewPadRight
        {
            get => _padRight;
            set => SetPad(ref _padRight, value);
        }

        public string NewPadTop
        {
            get => _padTop;
            set => SetPad(ref _padTop, value);
        }

        public string NewPadBottom
        {
            get => _padBottom;
            set => SetPad(ref _padBottom, value);
        }

        /// <summary>Why the padding typed in cannot be applied, or null when it can.</summary>
        public string Problem
        {
            get
            {
                if (!TryGetPadding(out var padding))
                {
                    return "Every padding value must be a whole number.";
                }

                return padding.Problem(_oldWidth, _oldHeight);
            }
        }

        public bool CanResize => Problem == null;

        public bool ResizeProject()
        {
            if (!TryGetPadding(out var padding) || padding.Problem(_oldWidth, _oldHeight) != null)
            {
                return false;
            }

            _projectManager.ResizeProject(padding);
            return true;
        }

        private void SetPad(ref string field, string value)
        {
            field = value;
            OnPropertyChanged(nameof(NewWidth));
            OnPropertyChanged(nameof(NewHeight));
            OnPropertyChanged(nameof(Problem));
            OnPropertyChanged(nameof(CanResize));
        }

        private bool TryGetPadding(out MapPadding padding)
        {
            var parsed = int.TryParse(_padLeft,   out int left)
                       & int.TryParse(_padRight,  out int right)
                       & int.TryParse(_padTop,    out int top)
                       & int.TryParse(_padBottom, out int bottom);

            padding = new MapPadding(left, right, top, bottom);
            return parsed;
        }
    }
}
