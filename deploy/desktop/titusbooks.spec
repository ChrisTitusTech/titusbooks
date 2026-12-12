Name: titusbooks
Version: %{app_version}
Release: 1
Summary: TitusBooks desktop bookkeeping client
License: LicenseRef-Unspecified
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
cat > %{buildroot}%{_datadir}/applications/titusbooks.desktop <<'ENTRY'
[Desktop Entry]
Type=Application
Name=TitusBooks
Exec=/opt/titusbooks-desktop/FinancialApp.Desktop
Terminal=false
Categories=Office;Finance;
ENTRY

%files
/opt/titusbooks-desktop
%{_datadir}/applications/titusbooks.desktop
