Add-Type -Path 'vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\bin\Mono.Cecil.dll'
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly('vendor\TShock-1.4.6\TShockLauncher\bin\Release\net9.0\bin\OTAPI.dll')
$mod = $asm.MainModule
function ScanType($t) {
  foreach ($m in $t.Methods) {
    if (-not $m.HasBody) { continue }
    $ins = $m.Body.Instructions
    for ($i = 0; $i -lt $ins.Count; $i++) {
      if ($ins[$i].Operand -and ($ins[$i].OpCode.Name -match 'stsfld') -and ($ins[$i].Operand.ToString() -match '::myPlayer')) {
        $prev = if ($i -gt 0) { $ins[$i - 1].ToString() } else { '' }
        Write-Output ($t.FullName + '::' + $m.Name + ' @ ' + $ins[$i].Offset + ' prev: ' + $prev)
      }
    }
  }
  foreach ($nt in $t.NestedTypes) { ScanType $nt }
}
foreach ($t in $mod.Types) { ScanType $t }
