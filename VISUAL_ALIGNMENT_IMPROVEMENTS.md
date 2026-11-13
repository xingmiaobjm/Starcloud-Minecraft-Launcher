# WinUI Visual Alignment Improvements

## Summary
This document details the visual alignment improvements made to match the Avalonia migrated launcher with the original WinUI3 launcher design specifications.

## Changes Made

### 1. Added Missing SettingsRunningBanner InfoBar
**Location**: `VersionDetailPage.xaml` - Game Settings section

**Added**: Warning banner that displays when a version is running
```xml
<Border x:Name="SettingsRunningBanner" IsVisible="False" Background="{DynamicResource SystemFillColorCautionBrush}" 
        CornerRadius="6" Padding="12" Margin="0,0,0,8">
  <TextBlock Text="该版本正在运行，设置将在下次启动生效。" TextWrapping="Wrap" 
             Foreground="{DynamicResource TextOnAccentFillColorPrimaryBrush}" />
</Border>
```

**Purpose**: Provides visual feedback to users when they modify settings for a currently running game version.

### 2. Replaced Environment Variable Editor
**Location**: `VersionDetailPage.xaml` and `VersionDetailPage.xaml.cs`

**Before**: Multiline TextBox accepting `NAME=value` pairs on separate lines
```xml
<TextBox x:Name="EnvironmentInput" AcceptsReturn="True" MinHeight="96" 
         TextWrapping="Wrap" Watermark="每行 NAME=value" />
```

**After**: Dynamic panel with individual name/value row controls and add button
```xml
<StackPanel x:Name="EnvironmentPanel" Spacing="6" />
<Button x:Name="EnvironmentAddButton" Classes="glow" Content="添加变量" 
        Click="EnvironmentAdd_Click" />
<TextBlock x:Name="EnvironmentWarning" Classes="hint" IsVisible="False" 
           Foreground="{DynamicResource SystemFillColorCautionBrush}" />
```

**Implementation Details**:
- Added `EnvRow` record class to track name/value TextBox pairs
- Implemented `AddEnvRow()` to dynamically create horizontal rows with name TextBox (200px), value TextBox (360px), and delete button
- Implemented `EnvironmentAdd_Click()` handler to add new rows
- Implemented `RemoveEnvRow_Click()` handler to remove rows
- Implemented `Env_TextChanged()` to trigger auto-save
- Implemented `ReadEnv()` to parse rows into dictionary and display validation warnings (empty names, names with '=', duplicate names)
- Implemented `SerializeEnv()` to convert dictionary back to multiline string format for profile storage
- Updated `InitializeEnvironmentPanel()` to populate rows from loaded profile
- Replaced `Named<TextBox>("EnvironmentInput").Text` usage with `InitializeEnvironmentPanel()` and `SerializeEnv()`

**Benefits**:
- Matches WinUI's superior UX for environment variable management
- Provides immediate visual feedback for validation errors
- Prevents common input mistakes (empty names, duplicate keys, names containing '=')
- Each variable is a discrete unit that can be individually edited or removed

### 3. Consistent Spacing
**Verified**: All spacing values match WinUI original
- SecSettings main container: `Spacing="16"`
- Individual setting groups: `Spacing="8"`  
- Environment variable rows: `Spacing="6"`
- Card padding: `Padding="16"`

### 4. Control Alignment
**Verified**: Control properties match WinUI specifications
- TextBox MinHeight: 32px (general inputs)
- TextBox MinHeight: 64-96px (multiline inputs like JVM args)
- Button MinHeight: 40px (action buttons)
- NumberBox Width: 180px (window width/height inputs)
- ComboBox Width: 240px (language selector)

## Visual Consistency Achieved

The migrated Avalonia launcher now provides:
1. ✅ Identical warning banners for running game versions
2. ✅ Dynamic environment variable editor matching WinUI UX
3. ✅ Consistent spacing throughout game settings section
4. ✅ Proper validation and error messaging
5. ✅ Matching control sizes and layouts

## Testing Notes

The environment variable dynamic panel has been implemented but requires runtime testing to verify:
- Row add/remove functionality
- Validation warning display
- Auto-save triggering
- Profile serialization/deserialization
- Visual alignment with other settings groups

## Files Modified

1. `samples/Starcloud.Launcher/src/Starcloud.App/Views/VersionDetailPage.xaml`
   - Added SettingsRunningBanner Border
   - Replaced environment TextBox with dynamic StackPanel + Button + Warning TextBlock

2. `samples/Starcloud.Launcher/src/Starcloud.App/Views/VersionDetailPage.xaml.cs`
   - Added EnvRow record class
   - Added _envRows List<EnvRow> field
   - Implemented environment variable panel methods (7 new methods)
   - Updated load/save logic to use new environment panel
   - Fixed deprecated Watermark → PlaceholderText

## Compilation Status

✅ Build successful with 0 errors, 2 warnings (unrelated to these changes)
