Name: titusbooks
Version: %{app_version}
Release: 1
Summary: TitusBooks desktop bookkeeping client
License: MIT
ExclusiveArch: x86_64
Requires: fontconfig, libX11, libICE, libSM, libicu, openssl-libs, zlib
# Keep the self-contained .NET runtime intact and private to this application.
AutoReqProv: no
%global debug_package %{nil}
%global __os_install_post %{nil}

%description
Avalonia desktop client for a TitusBooks API host.

%install
mkdir -p %{buildroot}/opt/titusbooks-desktop %{buildroot}%{_datadir}/applications
cp -a %{_topdir}/publish/. %{buildroot}/opt/titusbooks-desktop/
mkdir -p %{buildroot}%{_licensedir}/%{name}
mv %{buildroot}/opt/titusbooks-desktop/LICENSE %{buildroot}%{_licensedir}/%{name}/LICENSE
cat > %{buildroot}%{_datadir}/applications/titusbooks.desktop <<'ENTRY'
[Desktop Entry]
Type=Application
Name=TitusBooks
Exec=/opt/titusbooks-desktop/FinancialApp.Desktop
Terminal=false
Categories=Office;Finance;
ENTRY

%files
%license %{_licensedir}/%{name}/LICENSE
/opt/titusbooks-desktop
%{_datadir}/applications/titusbooks.desktop
