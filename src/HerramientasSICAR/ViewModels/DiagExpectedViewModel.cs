using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HerramientasSICAR.Core.Expected;
using HerramientasSICAR.Core.Programs;
using HerramientasSICAR.Helpers;
using HerramientasSICAR.Logic;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TiaConnector.Contracts;

namespace HerramientasSICAR.ViewModels
{
    /// <summary>
    /// DiagExpected (manual SICAR C18, 3.4.2): rellena los DB de estado esperado (DiagExpectedStateSeqNNN_DB) a partir de
    /// las secuencias y de las llamadas de los FB de layout. Escanea el programa entero del PLC (exportado a %TEMP% o una
    /// carpeta exportada a mano), enseña por secuencia el valor calculado de cada componente en cada paso frente al que
    /// tiene hoy el DB, deja cambiarlo y genera los XML de los DB marcados o los importa en TIA. Los DB son los del
    /// estándar: solo se cambia su contenido, nunca se crean.
    /// </summary>
    public partial class DiagExpectedViewModel : Tool
    {
        private PlcProgram _program;
        private SignalModel _model;

        // PLC del que se exportó el programa; null si se abrió una carpeta a mano.
        private string _plc;

        public DiagExpectedViewModel(ToolContext context) : base(context)
        {
        }

        public override string Name => "DiagExpected";
        public override string Description => L.T("Calcula el estado esperado de válvulas y detectores de pieza en cada paso de las secuencias y rellena con él los DB DiagExpectedStateSeq del layout de útiles.");
        public override string Icon => "list-checks";

        // Puede abrir una carpeta ya exportada sin conexión; exportar e importar necesitan el proyecto.
        public override bool UsesTia => false;

        public ObservableCollection<ExpectedNode> Tree { get; } = new ObservableCollection<ExpectedNode>();
        private readonly List<SequenceView> _sequences = new List<SequenceView>();

        [ObservableProperty]
        private ExpectedNode _selectedNode;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasSequence))]
        private SequenceView _selected;

        /// <summary>De dónde sale el programa que se está viendo.</summary>
        [ObservableProperty]
        private string _source = "";

        [ObservableProperty]
        private string _summary = "";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasProgram))]
        private bool _loading;

        public bool HasProgram => _program != null && !Loading;
        public bool HasSequences => HasProgram && _sequences.Count > 0;
        public bool HasSequence => Selected != null;
        public int CheckedCount => _sequences.Count(s => s.IsChecked && s.CanGenerate);
        public string GenerateText => L.T("Generar XML ({0})…", CheckedCount);
        public string ImportText => L.T("Importar en TIA ({0})", CheckedCount);

        // ------------------------------------------------------------------ Escanear

        [RelayCommand(CanExecute = nameof(CanUseTia))]
        private async Task ExportFromTia()
        {
            if (!await CanDiscardEdits())
                return;
            string plc = await ChoosePlc(L.T("Escanear desde TIA"), L.T("Escanear"));
            if (plc == null)
                return;

            // Se exporta a %TEMP% y se borra en cuanto se ha leído: en la carpeta del proyecto no queda nada.
            using (var temp = new TempFolder())
            {
                bool exported = false;
                var skipped = new List<string>();
                await ToolContext.Work(L.T("Compilando y exportando el programa de {0}…", plc), async () =>
                {
                    var result = await CompileAndExport(plc, temp.Path, skipped);
                    exported = !result.Stopped;
                    if (!exported)
                    {
                        ToolContext.SetFailures(skipped);
                        ToolContext.ShowStatus(L.T("TIA Portal se ha cerrado o ya no tiene el proyecto abierto: se para aquí y quedan {0} sin hacer.", result.Remaining), error: true);
                    }
                });
                if (!exported)
                    return;
                await Load(temp.Path, L.T("{0} · {1} (exportado de TIA)", ToolContext.ProjectFile.Name, plc), plc, ToolContext.ProjectFile.EditingLanguage, skipped);
            }
        }

        [RelayCommand(CanExecute = nameof(Idle))]
        private async Task OpenFolder()
        {
            if (!await CanDiscardEdits())
                return;
            string folder = await ToolContext.Dialogs.ChooseFolder(L.T("Carpeta con el programa exportado del PLC"), _openedFolder);
            if (folder == null)
                return;
            _openedFolder = folder;
            await Load(folder, folder, null, ToolContext.ProjectFile?.EditingLanguage ?? "es-ES", new List<string>());
        }

        // Última carpeta abierta a mano, para empezar ahí el diálogo.
        private string _openedFolder;

        private async Task Load(string folder, string source, string plc, string editingLanguage, List<string> skipped)
        {
            _program = null;
            _plc = plc;
            Source = source;
            Clear();

            await ToolContext.Work(L.T("Leyendo el programa exportado…"), async () =>
            {
                Loading = true;
                try
                {
                    var (program, scan) = await Task.Run(() =>
                    {
                        var p = PlcProgram.Load(folder, editingLanguage);
                        return (p, ExpectedScan.Run(p, ExpectedStateDb.LoadAll(folder)));
                    });
                    _program = program;
                    _model = ExpectedScan.ModelOf(program);
                    Build(scan);
                    ToolContext.SetFailures(skipped.Concat(program.Warnings));
                    ToolContext.ShowStatus(skipped.Count == 0
                        ? Summary
                        : L.T("{0}. {1} objeto(s) no se han exportado (ver abajo).", Summary, skipped.Count), error: skipped.Count > 0);
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is System.Xml.XmlException)
                {
                    _program = null;
                    ToolContext.ShowStatus(L.T("No se pudo leer la exportación: {0}", e.Message), error: true);
                }
                finally
                {
                    Loading = false;
                    UpdateView();
                }
            });
        }

        private void Clear()
        {
            foreach (var sequence in _sequences)
                sequence.AddRequested -= OnAddRequested;
            _sequences.Clear();
            Tree.Clear();
            Selected = null;
            UpdateView();
        }

        private void Build(IReadOnlyList<ExpectedSequence> scan)
        {
            string language = L.Language == L.English ? "english" : "espanol";
            foreach (var sequence in scan)
            {
                var zone = _program.OperationModeOf(sequence.Sequence) is int om ? $"OM{om}" : "*";
                var view = new SequenceView(sequence, zone, language, Changed);
                view.AddRequested += OnAddRequested;
                view.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(SequenceView.IsChecked))
                        Changed();
                };
                _sequences.Add(view);
            }

            // Un nodo por OM (en orden; las secuencias sin OM, al final), plegados salvo el de la secuencia elegida.
            foreach (var zone in _sequences.GroupBy(s => s.Zone)
                         .OrderBy(g => g.Key == "*" ? int.MaxValue : int.TryParse(g.Key.Substring(2), out int n) ? n : int.MaxValue - 1))
            {
                var node = new ExpectedNode(zone.Key == "*" ? L.T("Sin OM") : zone.Key);
                foreach (var sequence in zone)
                    node.Children.Add(new ExpectedNode(sequence.Text, sequence));
                Tree.Add(node);
            }

            int components = _sequences.Sum(s => s.Rows.Count);
            int changed = _sequences.Count(s => s.HasChanges);
            int errors = _sequences.Count(s => s.HasErrors);
            Summary = L.T("{0} secuencias con {1} componentes: {2} con cambios, {3} con errores", _sequences.Count, components, changed, errors);
            var first = _sequences.FirstOrDefault(s => s.HasErrors) ?? _sequences.FirstOrDefault(s => s.HasChanges) ?? _sequences.FirstOrDefault();
            Select(first);
        }

        private void Select(SequenceView sequence)
        {
            Selected = sequence;
            foreach (var zone in Tree)
            {
                var node = zone.Children.FirstOrDefault(n => n.Sequence == sequence);
                if (node == null)
                    continue;
                zone.IsExpanded = true;
                if (SelectedNode != node)
                    SelectedNode = node;
            }
        }

        partial void OnSelectedNodeChanged(ExpectedNode value)
        {
            if (value?.Sequence != null && value.Sequence != Selected)
                Selected = value.Sequence;
        }

        private void OnAddRequested(SequenceView sequence, UnlinkedSignal signal)
        {
            if (_model == null)
                return;
            sequence.Add(signal, ExpectedScan.Added(signal.Component, sequence.Sequence, _model));
        }

        // Si hay cambios a mano sin generar, se pregunta antes de perderlos.
        private async Task<bool> CanDiscardEdits()
        {
            if (!_sequences.Any(s => s.HasEdits))
                return true;
            return await ToolContext.Dialogs.Confirm(L.T("Cambios sin generar"),
                L.T("Has cambiado a mano valores o componentes que aún no se han generado ni importado. Si vuelves a escanear, se pierden."),
                L.T("Escanear igualmente"));
        }

        // ------------------------------------------------------------------ AWL

        [RelayCommand]
        private async Task ShowAwl(ExpectedRowView row)
        {
            if (row?.Row.Component == null)
                return;
            string awl = AwlOf(row);
            await ToolContext.Dialogs.ShowCode(L.T("AWL de {0}", row.Member),
                L.T("Pégalo en un segmento AWL nuevo encima de la llamada del componente en {0}. Escribe en el DB el estado esperado de los pasos que dependen del modo.", row.Row.Component.Block ?? "?"),
                awl);
        }

        // Los AWL de los componentes de un mismo FB de layout se pegan en ese FB y sus etiquetas no pueden repetirse: se
        // numeran seguidas por todo el FB, en el orden de las llamadas, y a cada componente le tocan las que siguen a las
        // de los anteriores.
        internal string AwlOf(ExpectedRowView row)
        {
            var block = row.Row.Component.Block;
            var labels = new AwlLabels();
            var sameBlock = _sequences.SelectMany(s => s.Rows)
                .Where(r => r.HasVariants && r.Row.Component != null && r.Row.Component.Block == block)
                .OrderBy(r => r.Row.Component.Network).ThenBy(r => r.Member, StringComparer.Ordinal);
            foreach (var other in sameBlock)
            {
                string awl = ExpectedAwl.For(other.Row.Component, other.Variants(), labels);
                if (ReferenceEquals(other, row))
                    return awl;
            }
            return ExpectedAwl.For(row.Row.Component, row.Variants(), labels);
        }

        // ------------------------------------------------------------------ Generar e importar

        private bool CanGenerate() => Idle && HasProgram && CheckedCount > 0;

        private bool CanImport() => CanUseTia && HasProgram && CheckedCount > 0;

        [RelayCommand(CanExecute = nameof(CanGenerate))]
        private async Task Generate()
        {
            var settings = ToolContext.Settings;
            string initial = Directory.Exists(settings.LastDiagExpectedFolder) ? settings.LastDiagExpectedFolder : ToolContext.ProjectFile?.ProjectFolder;
            string folder = await ToolContext.Dialogs.ChooseFolder(L.T("Carpeta donde dejar los XML de los DB"), initial);
            if (folder == null)
                return;
            settings.LastDiagExpectedFolder = folder;
            settings.Save();

            await ToolContext.Work(L.T("Generando…"), async () =>
            {
                var files = await Task.Run(() => Write(folder));
                ToolContext.ShowStatus(L.T("{0} DB generados en {1}.", files.Count, folder));
            });
        }

        [RelayCommand(CanExecute = nameof(CanImport))]
        private async Task Import()
        {
            string plc = _plc ?? await ChoosePlc(L.T("Importar en TIA"), L.T("Importar"));
            if (plc == null)
                return;
            var checkedSequences = Checked().ToList();
            bool accepted = await ToolContext.Dialogs.Confirm(L.T("Importar en TIA"),
                L.T("Se van a sobrescribir {0} DB de estado esperado en {1}:\n\n{2}\n\nCambian los valores de arranque: al cargar en el PLC, reinicializa esos DB para que tomen los nuevos.",
                    checkedSequences.Count, plc, string.Join("\n", checkedSequences.Select(s => s.DbName))),
                L.T("Importar"));
            if (!accepted)
                return;

            await ToolContext.Work(L.T("Importando…"), async () =>
            {
                using (var temp = new TempFolder())
                {
                    var files = await Task.Run(() => Write(temp.Path));
                    var tia = await ToolContext.TiaAsync();
                    var result = await tia.ImportBlocksAsync(new ImportBlocksArgs
                    {
                        // Los DB ya existen: se importan encima, en su carpeta.
                        Files = files.Select(f => new ImportFile { Path = f, Plc = plc, UseExistingFolder = true }).ToList(),
                        CompileAfter = true,
                    }, ToolContext.TiaProgress());
                    ToolContext.ShowResult(result, L.T("{0} DB importados en {1}. Guarda el proyecto en TIA y reinicializa esos DB al cargar.", result.Succeeded, plc), importing: true);
                }
            });
        }

        private IEnumerable<SequenceView> Checked() => _sequences.Where(s => s.IsChecked && s.CanGenerate);

        // Escribe un XML por DB marcado en la carpeta y devuelve sus rutas. Sobre una copia del DB leído: así se puede
        // generar varias veces con lo que haya en la tabla.
        private List<string> Write(string folder)
        {
            var files = new List<string>();
            foreach (var sequence in Checked())
            {
                var db = sequence.Sequence.Db.Copy();
                foreach (var row in sequence.Rows)
                {
                    if (row.IsRemoved)
                    {
                        db.RemoveMember(row.Member);
                        continue;
                    }
                    db.AddMember(row.Member);
                    db.SetValues(row.Member, row.Values());
                }
                string path = Path.Combine(folder, FileRules.SafeName(db.Name) + ".xml");
                db.Save(path);
                files.Add(path);
            }
            return files;
        }

        // ------------------------------------------------------------------ Vista

        private void Changed()
        {
            OnPropertyChanged(nameof(CheckedCount));
            OnPropertyChanged(nameof(GenerateText));
            OnPropertyChanged(nameof(ImportText));
            GenerateCommand.NotifyCanExecuteChanged();
            ImportCommand.NotifyCanExecuteChanged();
        }

        private void UpdateView()
        {
            OnPropertyChanged(nameof(HasProgram));
            OnPropertyChanged(nameof(HasSequences));
            Changed();
        }

        protected override void UpdateCommands()
        {
            ExportFromTiaCommand.NotifyCanExecuteChanged();
            OpenFolderCommand.NotifyCanExecuteChanged();
            GenerateCommand.NotifyCanExecuteChanged();
            ImportCommand.NotifyCanExecuteChanged();
        }
    }
}
