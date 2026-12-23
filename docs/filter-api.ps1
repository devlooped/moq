param([Parameter(Mandatory)] [string] $Path)

$ErrorActionPreference = 'Stop'
$api = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
$hidden = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)

# Lunet groups a type and its members on one metadata page. Only the type's
# attributes decide whether to remove the page, including all its member UIDs.
foreach ($page in $api.items) {
    $type = $page.items[0]
    foreach ($attribute in $type.attributes) {
        if ($attribute.type -eq 'System.ComponentModel.EditorBrowsableAttribute' -and
            $attribute.arguments[0].value -eq [int][ComponentModel.EditorBrowsableState]::Never) {
            foreach ($item in $page.items) {
                $hidden[$item.uid] = $item.name
            }
        }
    }
}

if ($hidden.Count -eq 0) { return }

$api.items = @($api.items.Where({ !$hidden.ContainsKey($_.items[0].uid) }))
foreach ($page in $api.items) {
    # Lunet also prints inherited interfaces in the C# declaration.
    $type = $page.items[0]
    foreach ($interface in $type.implements) {
        if ($hidden.ContainsKey($interface)) {
            $name = [regex]::Escape($hidden[$interface])
            $type.syntax.content = $type.syntax.content -creplace " : $name, ", " : " -creplace "( : |, )$name(?=, | where |$)", ""
        }
    }

    foreach ($item in $page.items) {
        foreach ($key in 'children', 'derivedClasses', 'implements', 'inheritance', 'inheritedMembers') {
            if ($item[$key]) {
                $item[$key] = @($item[$key].Where({ !$hidden.ContainsKey($_) }))
            }
        }
    }
}

$api | ConvertTo-Json -Depth 100 -Compress | Set-Content -LiteralPath $Path -Encoding utf8
