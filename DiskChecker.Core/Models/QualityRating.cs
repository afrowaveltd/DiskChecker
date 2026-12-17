namespace DiskChecker.Core.Models {
      public class QualityRating {
          public QualityGrade Grade { get; set; } = QualityGrade.C;
          public double Score { get; set; }
          public List<string> Warnings { get; set; } = new();
          /// <summary>Explains grade ceilings applied without changing the measured score.</summary>
          public List<string> GradeCeilingReasons { get; set; } = new();
          public QualityRating() { }
          public QualityRating(QualityGrade grade, double score) {
              Grade = grade;
              Score = score;
          }
      }
    }