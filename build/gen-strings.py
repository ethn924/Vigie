# Generates src/Vigie.App/Resources/Strings.resx (French, neutral) and Strings.en.resx from the table below.
# Edit the table, run: python build/gen-strings.py
import pathlib
from xml.sax.saxutils import escape

S = {
    # Navigation
    "Nav_Dashboard": ("Tableau de bord", "Dashboard"),
    "Nav_Optimize": ("Optimiser", "Optimize"),
    "Nav_Hardware": ("Matériel", "Hardware"),
    "Nav_Coverage": ("Couverture", "Coverage"),
    "Nav_Diagnostics": ("Diagnostic", "Diagnostics"),
    "Nav_Startup": ("Démarrage et applications", "Startup and apps"),
    "Nav_Gaming": ("Jeu", "Gaming"),
    "Nav_Network": ("Réseau", "Network"),
    "Nav_Maintenance": ("Maintenance", "Maintenance"),
    "Nav_Security": ("Sécurité", "Security"),
    "Nav_Benchmarks": ("Benchmarks", "Benchmarks"),
    "Nav_History": ("Historique", "History"),
    "Nav_Settings": ("Paramètres", "Settings"),
    # Common
    "Common_Analyze": ("Analyser", "Analyze"),
    "Common_Reanalyze": ("Relancer l'analyse", "Analyze again"),
    "Common_Simulate": ("Simulation (aucun changement réel)", "Simulation (no real change)"),
    "Common_Apply": ("Appliquer", "Apply"),
    "Common_Cancel": ("Annuler", "Cancel"),
    "Common_Close": ("Fermer", "Close"),
    "Common_Undo": ("Défaire", "Undo"),
    "Common_Export": ("Exporter", "Export"),
    "Common_Refresh": ("Actualiser", "Refresh"),
    "Common_ShowSensitive": ("Afficher les données sensibles", "Show sensitive data"),
    "Common_NoData": ("Non disponible", "Not available"),
    "Common_Source": ("Source", "Source"),
    "Common_Evidence": ("Preuves", "Evidence"),
    "Optimize_Button": ("Optimiser mon PC au maximum", "Optimize my PC to the max"),
    "App_Tagline": ("Diagnostic, optimisation et maintenance, sans magie et sans risque caché.", "Diagnostics, optimization and maintenance, with no magic and no hidden risk."),
    # Coverage
    "Coverage_Detected": ("Détectée", "Detected"),
    "Coverage_Partial": ("Partielle", "Partial"),
    "Coverage_NotAvailable": ("Non disponible", "Not available"),
    "Coverage_NotSupported": ("Non prise en charge", "Not supported"),
    "Coverage_ReadError": ("Erreur de lecture", "Read error"),
    "Reliability_High": ("Fiabilité élevée", "High reliability"),
    "Reliability_Medium": ("Fiabilité moyenne", "Medium reliability"),
    "Reliability_Low": ("Fiabilité faible", "Low reliability"),
    # Recommendations
    "RecommendationClass_Safe": ("Sécurisée", "Safe"),
    "RecommendationClass_Moderate": ("Modérée", "Moderate"),
    "RecommendationClass_Advanced": ("Avancée", "Advanced"),
    "RecommendationClass_NotRecommended": ("Déconseillée", "Not recommended"),
    "RecommendationClass_NotApplicable": ("Non applicable", "Not applicable"),
    "RecommendationClass_NoImprovementExpected": ("Aucune amélioration attendue", "No improvement expected"),
    "RecommendationCategory_Performance": ("Performance", "Performance"),
    "RecommendationCategory_Stability": ("Stabilité", "Stability"),
    "RecommendationCategory_Power": ("Consommation", "Power"),
    "RecommendationCategory_Thermal": ("Température", "Thermal"),
    "RecommendationCategory_Maintenance": ("Maintenance", "Maintenance"),
    "RecommendationCategory_Security": ("Sécurité", "Security"),
    "RiskLevel_None": ("Aucun risque", "No risk"),
    "RiskLevel_Low": ("Risque faible", "Low risk"),
    "RiskLevel_Medium": ("Risque moyen", "Medium risk"),
    "RiskLevel_High": ("Risque élevé", "High risk"),
    "Reversibility_Reversible": ("Réversible", "Reversible"),
    "Reversibility_PartiallyReversible": ("Partiellement réversible", "Partially reversible"),
    "Reversibility_Irreversible": ("Irréversible", "Irreversible"),
    "Reversibility_NoStateChange": ("Aucun réglage modifié", "No setting changed"),
    "GainLikelihood_Unlikely": ("Gain peu probable", "Gain unlikely"),
    "GainLikelihood_Possible": ("Gain possible", "Gain possible"),
    "GainLikelihood_Likely": ("Gain probable", "Gain likely"),
    "GainLikelihood_Certain": ("Gain certain", "Gain certain"),
    # Findings
    "Severity_Info": ("Information", "Information"),
    "Severity_Low": ("Faible", "Low"),
    "Severity_Medium": ("Moyenne", "Medium"),
    "Severity_High": ("Élevée", "High"),
    "Severity_Critical": ("Critique", "Critical"),
    "Certainty_Confirmed": ("Confirmé", "Confirmed"),
    "Certainty_Warning": ("Signe anormal", "Abnormal sign"),
    "Certainty_Hypothesis": ("Hypothèse", "Hypothesis"),
    "HealthDomain_Cpu": ("Processeur", "Processor"),
    "HealthDomain_Gpu": ("Carte graphique", "Graphics"),
    "HealthDomain_Memory": ("Mémoire", "Memory"),
    "HealthDomain_Storage": ("Stockage", "Storage"),
    "HealthDomain_Thermal": ("Températures", "Thermals"),
    "HealthDomain_Drivers": ("Pilotes", "Drivers"),
    "HealthDomain_System": ("Système", "System"),
    "HealthDomain_Network": ("Réseau", "Network"),
    "HealthDomain_Security": ("Sécurité", "Security"),
    # Hardware categories
    "ComponentCategory_Cpu": ("Processeur", "Processor"),
    "ComponentCategory_Gpu": ("Carte graphique", "Graphics"),
    "ComponentCategory_Memory": ("Mémoire", "Memory"),
    "ComponentCategory_Motherboard": ("Carte mère", "Motherboard"),
    "ComponentCategory_Storage": ("Disques", "Disks"),
    "ComponentCategory_Volume": ("Volumes", "Volumes"),
    "ComponentCategory_Network": ("Réseau", "Network"),
    "ComponentCategory_Display": ("Écrans", "Displays"),
    "ComponentCategory_Audio": ("Audio", "Audio"),
    "ComponentCategory_Usb": ("USB", "USB"),
    "ComponentCategory_Input": ("Périphériques", "Input devices"),
    "ComponentCategory_Power": ("Alimentation", "Power"),
    "ComponentCategory_Cooling": ("Refroidissement", "Cooling"),
    "ComponentCategory_OperatingSystem": ("Windows", "Windows"),
    "ComponentCategory_Security": ("Sécurité", "Security"),
    # Optimize steps
    "OptimizeStep_Diagnose": ("Diagnostic", "Diagnose"),
    "OptimizeStep_Detect": ("Détection", "Detect"),
    "OptimizeStep_Evaluate": ("Évaluation", "Evaluate"),
    "OptimizeStep_Plan": ("Plan", "Plan"),
    "OptimizeStep_Present": ("Présentation", "Review"),
    "OptimizeStep_Prepare": ("Préparation", "Prepare"),
    "OptimizeStep_Execute": ("Exécution", "Apply"),
    "OptimizeStep_Verify": ("Vérification", "Verify"),
    "OptimizeStep_Report": ("Bilan", "Report"),
    "TransactionStatus_Committed": ("Appliquée", "Applied"),
    "TransactionStatus_NothingToDo": ("Rien à faire", "Nothing to do"),
    "TransactionStatus_RejectedBeforeChanges": ("Refusée avant tout changement", "Rejected before any change"),
    "TransactionStatus_RolledBack": ("Annulée et restaurée", "Rolled back"),
    "TransactionStatus_RollbackFailed": ("Retour arrière incomplet", "Rollback failed"),
    "TransactionStatus_Cancelled": ("Interrompue", "Cancelled"),
}

HEADER = """<?xml version="1.0" encoding="utf-8"?>
<root>
  <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>
  <resheader name="version"><value>2.0</value></resheader>
  <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
"""

root = pathlib.Path(__file__).resolve().parent.parent / "src" / "Vigie.App" / "Resources"
root.mkdir(parents=True, exist_ok=True)
for index, name in ((0, "Strings.resx"), (1, "Strings.en.resx")):
    lines = [HEADER]
    for key, values in S.items():
        lines.append(f'  <data name="{key}" xml:space="preserve"><value>{escape(values[index])}</value></data>\n')
    lines.append("</root>\n")
    (root / name).write_text("".join(lines), encoding="utf-8")
print(f"{len(S)} chaînes")
