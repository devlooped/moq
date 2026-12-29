param([Parameter(Mandatory)] [string] $Path)

$ErrorActionPreference = 'Stop'
$api = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
$hidden = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)

function Test-Hidden($item) {
    foreach ($attribute in $item.attributes) {
        if ($attribute.type -eq 'System.ComponentModel.EditorBrowsableAttribute' -and
            $attribute.arguments -and
            $attribute.arguments[0].value -eq [int][ComponentModel.EditorBrowsableState]::Never) {
            return $true
        }
    }
    return $false
}

# Lunet groups a type and its members on one metadata page. Exclude types marked
# EditorBrowsable(Never) with all their members unless the type has at least one
# non-hidden public extension method (in which case keep the type and only its
# non-hidden extension methods so they attach to the extended types), exclude
# individually marked members, and exclude static classes whose members are all
# excluded.
foreach ($page in $api.items) {
    $type = $page.items[0]
    if (Test-Hidden $type) {
        $hasVisibleExtension = $false
        for ($i = 1; $i -lt $page.items.Count; $i++) {
            $member = $page.items[$i]
            if ($member.isExtensionMethod -and -not (Test-Hidden $member)) {
                $hasVisibleExtension = $true
                break
            }
        }

        if (-not $hasVisibleExtension) {
            foreach ($item in $page.items) {
                $hidden[$item.uid] = $item.name
            }
            continue
        }

        for ($i = 1; $i -lt $page.items.Count; $i++) {
            $member = $page.items[$i]
            if (-not $member.isExtensionMethod -or (Test-Hidden $member)) {
                $hidden[$member.uid] = $member.name
            }
        }
        continue
    }

    $visibleMembers = 0
    $hiddenMembers = 0
    for ($i = 1; $i -lt $page.items.Count; $i++) {
        $member = $page.items[$i]
        if (Test-Hidden $member) {
            $hidden[$member.uid] = $member.name
            $hiddenMembers++
        } else {
            $visibleMembers++
        }
    }

    if ($hiddenMembers -gt 0 -and $visibleMembers -eq 0 -and
        $type.type -eq 'Class' -and $type.syntax -and $type.syntax.content -cmatch '\bstatic\s+class\b') {
        $hidden[$type.uid] = $type.name
    }
}

if ($hidden.Count -eq 0) { return }

$api.items = @($api.items.Where({ !$hidden.ContainsKey($_.items[0].uid) }))
foreach ($page in $api.items) {
    $page.items = @($page.items.Where({ !$hidden.ContainsKey($_.uid) }))

    # Include specialized generic references on this page whose definition or parent is hidden
    # (for example inherited generic methods or members inherited from a constructed generic base).
    $pageHidden = [Collections.Generic.Dictionary[string,string]]::new($hidden, [StringComparer]::Ordinal)
    foreach ($ref in $page.references) {
        if (($ref.definition -and $hidden.ContainsKey($ref.definition)) -or
            ($ref.parent -and $hidden.ContainsKey($ref.parent))) {
            $pageHidden[$ref.uid] = $ref.name ?? ''
        }
    }

    # Lunet also prints inherited interfaces in the C# declaration.
    $type = $page.items[0]
    foreach ($interface in $type.implements) {
        if ($pageHidden.ContainsKey($interface) -and $pageHidden[$interface]) {
            $name = [regex]::Escape($pageHidden[$interface])
            $type.syntax.content = $type.syntax.content -creplace " : $name, ", " : " -creplace "( : |, )$name(?=, | where |$)", ""
        }
    }

    $activeOverloads = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($item in $page.items) {
        if ($item.overload) {
            [void]$activeOverloads.Add($item.overload)
        }
        foreach ($key in 'children', 'derivedClasses', 'implements', 'inheritance', 'inheritedMembers') {
            if ($item[$key]) {
                $filtered = @($item[$key].Where({ !$pageHidden.ContainsKey($_) }))
                if ($filtered.Count -gt 0 -or $key -eq 'children') {
                    $item[$key] = $filtered
                } else {
                    $item.Remove($key)
                }
            }
        }
        if ($item.overridden -and $pageHidden.ContainsKey($item.overridden)) {
            $item.Remove('overridden')
        }
    }

    if ($page.references) {
        $typePrefix = "$($type.uid)."
        $page.references = @($page.references.Where({
            !$pageHidden.ContainsKey($_.uid) -and
            !($_.commentId -and $_.commentId.StartsWith('Overload:', [StringComparison]::Ordinal) -and
              $_.uid.StartsWith($typePrefix, [StringComparison]::Ordinal) -and
              !$activeOverloads.Contains($_.uid))
        }))
    }
}

$api | ConvertTo-Json -Depth 100 -Compress | Set-Content -LiteralPath $Path -Encoding utf8
