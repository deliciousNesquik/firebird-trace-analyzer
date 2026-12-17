namespace FirebirdTraceParser.Enums;

/// <summary> Типы фильтров. </summary>
public enum FilterType
{
    /// <summary>
    /// Автоматическое определение по типу свойства: резолвится при построении фильтра
    /// (FilteringService.DetermineFilterType, карта — Enums/README.md §2): enum → EnumMultiSelect,
    /// string → StringMultiSelect, DateTime → DateTimeRange, bool → Boolean,
    /// числа (включая беззнаковые) → NumericRange, прочее → TextSearch.
    /// Не подходит для статусных int-кодов (явный EnumMultiSelect, как у ErrorLines.ErrorCode),
    /// идентификаторов/портов/PID (явный StringMultiSelect) и длинных текстов вроде SQL
    /// (явный TextSearch). Кардинальность значений при резолве не учитывается — тип фильтра
    /// обязан быть детерминированным от файла к файлу.
    /// </summary>
    Auto,
    
    /// <summary>Enum список чекбоксов</summary>
    EnumMultiSelect,
    
    /// <summary>String множественный выбор + поиск</summary>
    StringMultiSelect,
    
    /// <summary>Числовой диапазон (int, long, decimal)</summary>
    NumericRange,
    
    /// <summary>Диапазон дат</summary>
    DateTimeRange,
    
    /// <summary>Boolean переключатель</summary>
    Boolean,
    
    /// <summary>Полнотекстовый поиск (для SQL, длинных текстов)</summary>
    TextSearch
}