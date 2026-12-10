using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HerramientasSICAR.Core.Expected;
using HerramientasSICAR.Core.Sicar;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;

namespace HerramientasSICAR.ViewModels
{
    /// <summary>Un valor que se puede elegir en una casilla: el carácter del DB y lo que significa.</summary>
    public sealed class ExpectedOption
    {
        public ExpectedOption(char value)
        {
            Value = value;
        }

        public char Value { get; }
        public string Text => ExpectedTexts.Meaning(Value);
        public string Menu => (Value == ExpectedChars.Empty ? "␣" : Value.ToString()) + "   " + Text;
    }

    /// <summary>Textos de los caracteres del estado esperado.</summary>
    public static class ExpectedTexts
    {
        public static string Meaning(char value) => value switch
        {
            ExpectedChars.On => L.T("Leyendo"),
            ExpectedChars.Off => L.T("Sin leer"),
            ExpectedChars.Rising => L.T("Pasa a leer"),
            ExpectedChars.Falling => L.T("Deja de leer"),
            ExpectedChars.Home => L.T("En reposo"),
            ExpectedChars.Work => L.T("En trabajo"),
            ExpectedChars.ToHome => L.T("Va a reposo"),
            ExpectedChars.ToWork => L.T("Va a trabajo"),
            _ => L.T("Sin vigilar"),
        };

        public static string Step(int step) => "S" + step.ToString("000", CultureInfo.InvariantCulture);
    }

    /// <summary>Columna de la tabla: un paso automático.</summary>
    public sealed class StepColumn
    {
        public StepColumn(SequenceStep step, string language)
        {
            Number = step.Number;
            Title = step.Title(language);
        }

        public int Number { get; }
        public string Label => ExpectedTexts.Step(Number);
        public string Title { get; }
        public string ToolTip => string.IsNullOrWhiteSpace(Title) ? Label : Label + "  " + Title;
    }

    /// <summary>Una casilla: el valor de un componente en un paso, editable.</summary>
    public sealed partial class ExpectedCellRow : ObservableObject
    {
        private readonly ExpectedRowView _row;

        public ExpectedCellRow(ExpectedRowView row, StepColumn step, ExpectedCell calculated, char current)
        {
            _row = row;
            Step = step;
            Calculated = calculated;
            Current = current;
            _value = calculated.Value;
        }

        public StepColumn Step { get; }
        public ExpectedCell Calculated { get; }

        /// <summary>Lo que tiene hoy el DB en este paso.</summary>
        public char Current { get; }

        public ComponentKind Kind => _row.Kind;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Text), nameof(ToolTip), nameof(IsEdited), nameof(IsDifferent), nameof(IsSame))]
        private char _value;

        public string Text => Value.ToString();
        public bool IsEdited => Value != Calculated.Value;
        public bool IsDifferent => Value != Current;
        public bool IsSame => !IsDifferent;
        public bool IsBranch => Calculated.Origin == ExpectedOrigin.Branch && !IsEdited;
        public bool IsVariant => Calculated.Origin == ExpectedOrigin.Variant && !IsEdited;
        public bool IsUnclear => Calculated.Origin is ExpectedOrigin.Conflict or ExpectedOrigin.Partial && !IsEdited;

        public IReadOnlyList<ExpectedOption> Options => ExpectedChars.For(Kind).Select(c => new ExpectedOption(c)).ToList();

        public string ToolTip
        {
            get
            {
                var lines = new List<string> { Step.ToolTip, ExpectedTexts.Meaning(Value) + "  (" + Value + ")" };
                if (IsDifferent)
                    lines.Add(L.T("En el DB ahora: {0} ({1})", ExpectedTexts.Meaning(Current), Current));
                if (IsEdited)
                    lines.Add(L.T("Cambiado a mano; calculado: {0} ({1})", ExpectedTexts.Meaning(Calculated.Value), Calculated.Value));
                switch (Calculated.Origin)
                {
                    case ExpectedOrigin.Branch:
                        lines.Add(L.T("Solo lo exigen algunas ramas en paralelo: revísalo."));
                        break;
                    case ExpectedOrigin.Variant:
                        lines.Add(L.T("Depende del modo (degradados, tipos de pieza…): en el DB va vacío y lo escribe el AWL del componente."));
                        lines.AddRange(Calculated.Variants.Where(v => v.Value != ExpectedChars.Empty).Select(v =>
                            "  " + v.Value + "  " + L.T("si") + " " + string.Join(" Y ", v.Conditions.Select(c => (c.Value ? "" : "NO ") + c.Key))));
                        break;
                    case ExpectedOrigin.Conflict:
                        lines.Add(L.T("Las ramas piden valores distintos según otras señales: decide tú."));
                        break;
                    case ExpectedOrigin.Partial:
                        lines.Add(L.T("El paso exige solo algunos cilindros de la válvula: decide tú."));
                        break;
                    case ExpectedOrigin.Kept:
                        lines.Add(L.T("Sin llamada de layout: se conserva el valor del DB."));
                        break;
                }
                return string.Join("\n", lines);
            }
        }

        partial void OnValueChanged(char value)
        {
            OnPropertyChanged(nameof(IsBranch));
            OnPropertyChanged(nameof(IsVariant));
            OnPropertyChanged(nameof(IsUnclear));
            _row.CellChanged();
        }

        [RelayCommand]
        private void Reset() => Value = Calculated.Value;

        /// <summary>Pone el valor si vale para el componente; devuelve si lo ha puesto.</summary>
        public bool TrySet(char value)
        {
            if (!ExpectedChars.IsValid(Kind, value))
                return false;
            Value = value;
            return true;
        }
    }

    /// <summary>Una fila de la tabla: un miembro del DB de estado esperado.</summary>
    public sealed partial class ExpectedRowView : ObservableObject
    {
        private readonly SequenceView _sequence;

        public ExpectedRowView(SequenceView sequence, ExpectedRow row, IReadOnlyList<StepColumn> steps, bool added = false)
        {
            _sequence = sequence;
            Row = row;
            IsAdded = added;
            foreach (var step in steps)
            {
                var calculated = row.Calculated.TryGetValue(step.Number, out var cell) ? cell : ExpectedCell.Empty;
                char current = row.Current.TryGetValue(step.Number, out var value) ? value : ExpectedChars.Empty;
                Cells.Add(new ExpectedCellRow(this, step, calculated, current));
            }
            var shown = new HashSet<int>(steps.Select(s => s.Number));
            Removed = row.Current.Where(c => !shown.Contains(c.Key)).OrderBy(c => c.Key).ToList();
        }

        public ExpectedRow Row { get; }
        public string Member => Row.Member;
        public ComponentKind Kind => Row.Kind;
        public bool IsValve => Kind == ComponentKind.Valve;
        public string KindText => IsValve ? L.T("Válvula") : L.T("Detector de pieza");
        public string IconKind => IsValve ? "replace" : "box";
        public ObservableCollection<ExpectedCellRow> Cells { get; } = new ObservableCollection<ExpectedCellRow>();

        /// <summary>Valores del DB en pasos que no existen o no se diagnostican: se borran al generar.</summary>
        public IReadOnlyList<KeyValuePair<int, char>> Removed { get; }

        public bool HasRemoved => Removed.Count > 0 && !IsRemoved;
        public string RemovedText => L.T("{0} se borran", Removed.Count);
        public string RemovedToolTip => L.T("Valores en pasos que no existen o son manuales:") + "\n" +
            string.Join("  ", Removed.Select(r => ExpectedTexts.Step(r.Key) + " " + r.Value));

        public bool IsDuplicated => Row.IsDuplicated;
        public string DuplicatedToolTip => L.T("Varias llamadas de layout configuran este miembro:") + "\n" +
            string.Join("\n", Row.Calls.Select(c => $"{c.Block}, " + L.T("segmento {0}", c.Network)));
        public bool IsUnused => Row.IsUnused;
        public bool IsAdded { get; }
        public string CallText => Row.Calls.FirstOrDefault() is { } call ? $"{call.Block} · " + L.T("segmento {0}", call.Network) : "";

        public bool HasVariants => Cells.Any(c => c.Calculated.Origin == ExpectedOrigin.Variant);

        /// <summary>El usuario ha pedido quitar el miembro del DB.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasRemoved), nameof(IsKept))]
        private bool _isRemoved;

        public bool IsKept => !IsRemoved;

        /// <summary>Hay algo que cambia en el DB al generar.</summary>
        public bool HasChanges => IsAdded || IsRemoved || Removed.Count > 0 || Cells.Any(c => c.IsDifferent);

        public bool HasEdits => Cells.Any(c => c.IsEdited) || IsAdded || IsRemoved;

        /// <summary>Valores que van al DB: los de la tabla; el resto de pasos, vacío.</summary>
        public Dictionary<int, char> Values() =>
            Cells.Where(c => c.Value != ExpectedChars.Empty).ToDictionary(c => c.Step.Number, c => c.Value);

        /// <summary>Paso → variantes, para el AWL.</summary>
        public Dictionary<int, IReadOnlyList<ExpectedVariant>> Variants() =>
            Cells.Where(c => c.IsVariant).ToDictionary(c => c.Step.Number, c => c.Calculated.Variants);

        internal void CellChanged() => _sequence.Changed();

        [RelayCommand]
        private void ResetRow()
        {
            foreach (var cell in Cells)
                cell.Value = cell.Calculated.Value;
        }

        partial void OnIsRemovedChanged(bool value) => _sequence.Changed();
    }

    /// <summary>Lo que se ve de una secuencia: su DB, sus pasos, sus filas y sus avisos.</summary>
    public sealed partial class SequenceView : ObservableObject
    {
        private readonly Action _changed;

        public SequenceView(ExpectedSequence sequence, string zone, string language, Action changed)
        {
            Sequence = sequence;
            Zone = zone;
            _changed = changed;
            Steps = sequence.Steps.Select(s => new StepColumn(s, language)).ToList();
            foreach (var row in sequence.Rows)
                Rows.Add(new ExpectedRowView(this, row, Steps));
            foreach (var unlinked in sequence.Unlinked)
                Unlinked.Add(unlinked);
            _isChecked = CanGenerate && HasChanges;
        }

        public ExpectedSequence Sequence { get; }
        public string Zone { get; }
        public int Number => Sequence.Sequence;
        public IReadOnlyList<StepColumn> Steps { get; }
        public ObservableCollection<ExpectedRowView> Rows { get; } = new ObservableCollection<ExpectedRowView>();
        public ObservableCollection<UnlinkedSignal> Unlinked { get; } = new ObservableCollection<UnlinkedSignal>();

        public string Text => $"{Number}  ·  {Sequence.Block?.Name ?? Sequence.DbName}";
        public string DbName => Sequence.Db?.Name ?? Sequence.DbName;
        public string Title => Sequence.Block != null ? $"{Sequence.Block.Name}  →  {DbName}" : DbName;

        /// <summary>Se puede generar: tiene DB y FB de secuencia.</summary>
        public bool CanGenerate => Sequence.Db != null && Sequence.Block != null;

        [ObservableProperty]
        private bool _isChecked;

        /// <summary>Algo cambia en el DB al generar (solo cuenta si se puede generar).</summary>
        public bool HasChanges => CanGenerate && Rows.Any(r => r.HasChanges);
        public bool HasEdits => Rows.Any(r => r.HasEdits);
        public int ChangeCount => CanGenerate ? Rows.Count(r => r.HasChanges) : 0;
        public string ChangeText => ChangeCount.ToString(CultureInfo.InvariantCulture);
        public bool HasErrors => Warnings.Count > 0;

        /// <summary>Aviso que no es un error: el DB tiene miembros pero el PLC no tiene su FB de secuencia (restos).</summary>
        public string Note => Sequence.Block == null
            ? L.T("El PLC no tiene el FB de secuencia {0}: los miembros del DB no tienen pasos con los que calcularse y no se puede generar.", Number)
            : null;

        public bool HasNote => Note != null;
        public bool HasUnlinked => Unlinked.Count > 0;
        public bool HasVariants => Rows.Any(r => r.HasVariants && r.IsKept);
        public string VariantsText => L.T("{0} componente(s) tienen casillas que dependen del modo. «Importar en TIA» mete su AWL en el FB de layout, antes de su llamada (con «Generar XML» va en el XML del FB); el botón AWL de su fila lo enseña. Sin él, esos pasos no se vigilan.",
            Rows.Count(r => r.HasVariants && r.IsKept));

        /// <summary>Errores de configuración que hay que ver antes de generar.</summary>
        public IReadOnlyList<string> Warnings
        {
            get
            {
                var warnings = new List<string>();
                if (Sequence.Db == null)
                    warnings.Add(L.T("El proyecto no tiene el DB {0}: las llamadas de layout apuntan a él pero no se puede generar.", Sequence.DbName));
                warnings.AddRange(Rows.Where(r => r.IsDuplicated).Select(r =>
                    L.T("{0}: lo configuran {1} llamadas de layout. Cada componente necesita su propio miembro.", r.Member, r.Row.Calls.Count)));
                foreach (var row in Rows.Where(r => r.Row.Component != null))
                {
                    var component = row.Row.Component;
                    foreach (var sensor in component.HomeSensors.Intersect(component.WorkSensors).Distinct())
                        warnings.Add(L.T("{0}: su llamada de layout ({1}, segmento {2}) tiene {3} en reposo y en trabajo. Revisa sus entradas Z…H / Z…W.",
                            row.Member, component.Block, component.Network, sensor));
                }
                return warnings;
            }
        }

        [RelayCommand]
        private void AddUnlinked(UnlinkedSignal signal) => AddRequested?.Invoke(this, signal);

        /// <summary>La herramienta calcula la fila del componente añadido (necesita el programa).</summary>
        public event Action<SequenceView, UnlinkedSignal> AddRequested;

        public void Add(UnlinkedSignal signal, ExpectedRow row)
        {
            Unlinked.Remove(signal);
            Rows.Add(new ExpectedRowView(this, row, Steps, added: true));
            OnPropertyChanged(nameof(HasUnlinked));
            Changed();
        }

        internal void Changed()
        {
            OnPropertyChanged(nameof(HasChanges));
            OnPropertyChanged(nameof(ChangeCount));
            OnPropertyChanged(nameof(ChangeText));
            OnPropertyChanged(nameof(HasVariants));
            OnPropertyChanged(nameof(VariantsText));
            if (HasChanges && CanGenerate)
                IsChecked = true;
            _changed();
        }
    }

    /// <summary>Nodo del árbol: un OM con sus secuencias, o una secuencia.</summary>
    public sealed partial class ExpectedNode : ObservableObject
    {
        public ExpectedNode(string text, SequenceView sequence = null)
        {
            Text = text;
            Sequence = sequence;
        }

        public string Text { get; }

        /// <summary>La secuencia, o null en un nodo de OM.</summary>
        public SequenceView Sequence { get; }
        public bool IsSequence => Sequence != null;
        public ObservableCollection<ExpectedNode> Children { get; } = new ObservableCollection<ExpectedNode>();

        [ObservableProperty]
        private bool _isExpanded;
    }
}
