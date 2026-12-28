# Run with powershell.exe -NoProfile -File scripts/test-server.ps1 after a Release build.
# Only LocalDB is used. No deployed server or application database is required.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Use Windows PowerShell 5.1 (powershell.exe).' }
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root 'CafeServer\bin\Release'
foreach ($file in 'Newtonsoft.Json.dll', 'Protocol.dll', 'CafeServer.exe') {
    $assembly = [Reflection.Assembly]::LoadFrom((Join-Path $bin $file))
}

function Read-Scalar([string]$sql) {
    $cmd.CommandText = $sql
    $cmd.ExecuteScalar()
}

function Invoke-CafeTest($type, $data, $failCode = '') {
    $req = [Protocol.PacketMessage]::new()
    $req.Type = $type
    $req.PayloadJson = $data | ConvertTo-Json -Depth 6 -Compress
    $reply = $handler.Invoke($null, @($session.PSObject.BaseObject, $req.PSObject.BaseObject)).GetAwaiter().GetResult()
    if ($failCode) {
        if ($reply.Success -or $reply.ErrorCode -ne $failCode) {
            throw "$type expected $failCode, received $($reply.ErrorCode) $($reply.Message)"
        }
        return
    }
    if (!$reply.Success) { throw "$type $($reply.ErrorCode) $($reply.Message)" }
    $reply.PayloadJson | ConvertFrom-Json
}

# Only use the schema and audit trigger. Never run the CAFE database setup or demo inserts.
$batches = (Get-Content -LiteralPath (Join-Path $root 'DATABASE.sql') -Raw -Encoding UTF8) -split '(?m)^GO\s*$'
$schema = $batches[2..11]
if ($schema[9] -notmatch 'CREATE TRIGGER' -or $schema -match '\b(USE|(?:CREATE|ALTER|DROP)\s+DATABASE)\b') {
    throw 'Unexpected DATABASE.sql layout. Check the schema batches.'
}
$base = 'Data Source=(localdb)\MSSQLLocalDB;Integrated Security=True;Pooling=False;Initial Catalog='
$dbName = 'CafeTest_' + [Guid]::NewGuid().ToString('N')
$master = [Data.SqlClient.SqlConnection]::new($base + 'master')
$master.Open()
$admin = $master.CreateCommand()
$admin.CommandText = "CREATE DATABASE [$dbName]"
[void]$admin.ExecuteNonQuery()
try {
    $db = [Data.SqlClient.SqlConnection]::new($base + $dbName)
    $db.Open()
    $cmd = $db.CreateCommand()
    foreach ($sql in $schema) {
        $cmd.CommandText = $sql
        [void]$cmd.ExecuteNonQuery()
    }
    $cmd.CommandText = @"
INSERT INTO Users(Username, PasswordHash, FullName) VALUES ('cashier','','A'), ('manager','','B');
INSERT INTO Categories(CategoryName) VALUES (N'Test');
INSERT INTO Products(CategoryId, ProductName, Price) VALUES (1,N'Trà đào',25000);
INSERT INTO Tables(TableName) VALUES (N'Bàn 1'), (N'Bàn 2'), (N'Bàn 3');
"@
    [void]$cmd.ExecuteNonQuery()
    [CafeServer.DAL.DatabaseHelper]::ConnectionString = $base + $dbName
    if ([CafeServer.DAL.DatabaseHelper]::GetConnection().Database -ne $dbName) { throw 'Unexpected database' }
    $pos = [CafeServer.DAL.PosServiceDAL]::new()
    $adapter = [CafeServer.DAL.ServerDataAdapter]::new($null, $null, $pos)
    $program = $assembly.GetType('CafeServer.Program', $true)
    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    $program.GetField('_posDal', $flags).SetValue($null, $pos)
    $program.GetField('_adapter', $flags).SetValue($null, $adapter)
    $handler = $program.GetMethod('ProcessRequestAsync', $flags)
    $session = [Activator]::CreateInstance($assembly.GetType('CafeServer.ClientSession'))
    $session.Username = 'manager'
    $session.Role = 'Admin'

    $pair = @{ SourceTableId = 1; TargetTableId = 2 }
    Invoke-CafeTest MERGE_TABLE_REQ $pair TABLE_CHANGED
    $null = Invoke-CafeTest ADD_ITEM_REQ @{ TableId = 1; ProductId = 1; Quantity = 2 }
    Invoke-CafeTest MERGE_TABLE_REQ $pair TABLE_CHANGED
    $null = Invoke-CafeTest ADD_ITEM_REQ @{ TableId = 2; ProductId = 1; Quantity = 1 }
    Invoke-CafeTest MOVE_TABLE_REQ $pair TABLE_CHANGED
    if ((Read-Scalar 'SELECT COUNT(DISTINCT TableId) FROM Bills WHERE Status=0') -ne 2) { throw 'Invalid move changed bills' }
    $null = Invoke-CafeTest MOVE_TABLE_REQ @{ SourceTableId = 1; TargetTableId = 3 }
    $null = Invoke-CafeTest MERGE_TABLE_REQ @{ SourceTableId = 3; TargetTableId = 2 }
    if ((Read-Scalar 'SELECT COUNT(*) FROM Bills WHERE Status=0') -ne 1 -or
        (Read-Scalar 'SELECT TotalAmount FROM Bills WHERE TableId=2') -ne 75000 -or
        (Read-Scalar "SELECT COUNT(*) FROM Tables WHERE TableId IN (1,3) AND Status=N'Trống'") -ne 2) {
        throw 'Move or merge corrupted the bill or table state'
    }
    'PASS MoveAndMerge'

    $tx = @{
        TableId = 2; TableName = 'Bàn 2'; StaffUsername = 'cashier'; PaymentMethod = 'Cash'
        CheckInTimeUtc = [DateTime]::UtcNow.AddMinutes(-5).ToString('o')
        CheckOutTimeUtc = [DateTime]::UtcNow.ToString('o'); FinalAmount = 50000
        Items = @(
            @{ ProductId = 1; Quantity = 1; UnitPrice = 25000; Note = 'Ít đá' }
            @{ ProductId = 1; Quantity = 1; UnitPrice = 25000; Note = 'Không đường' }
        )
    }
    Invoke-CafeTest SYNC_OFFLINE_TX_REQ $tx INVALID_OFFLINE_TX
    $tx.ClientTxId = [Guid]::Empty.ToString()
    Invoke-CafeTest SYNC_OFFLINE_TX_REQ $tx INVALID_OFFLINE_TX
    $tx.ClientTxId = 'invalid'
    Invoke-CafeTest SYNC_OFFLINE_TX_REQ $tx INVALID_OFFLINE_TX
    $tx.ClientTxId = [Guid]::NewGuid().ToString()
    $first = Invoke-CafeTest SYNC_OFFLINE_TX_REQ $tx
    $retry = Invoke-CafeTest SYNC_OFFLINE_TX_REQ $tx
    $id = [int]$first.ServerBillId
    if ($id -le 0 -or $first.IsDuplicate -or !$first.HasConflict -or !$retry.IsDuplicate -or
        $retry.ServerBillId -ne $id -or (Read-Scalar 'SELECT COUNT(*) FROM Bills WHERE Status=1') -ne 1 -or
        (Read-Scalar 'SELECT TotalAmount FROM Bills WHERE TableId=2 AND Status=0') -ne 75000) {
        throw 'Offline replay or occupied-table conflict failed'
    }
    if ((Read-Scalar "SELECT Username FROM Users u JOIN Bills b ON b.UserId=u.UserId WHERE BillId=$id AND TotalAmount=50000") -ne 'cashier' -or
        (Read-Scalar "SELECT COUNT(DISTINCT Note) FROM BillDetails WHERE BillId=$id AND Note IN (N'Ít đá',N'Không đường') AND KitchenStatus=N'Đã phục vụ'") -ne 2) {
        throw 'Offline notes, total, kitchen status or original cashier lost'
    }
    'PASS OfflineSyncAndRetry'

    # Use fixed dates and a paid bill on the boundary between two shifts.
    $cmd.CommandText = @"
INSERT INTO Bills(TableId, CheckInTime, CheckOutTime, TotalAmount, Status) VALUES
    (1, '20200102', '2020-01-02T06:59:59', 10000, 1),
    (1, '20200102', '2020-01-02T07:00:00', 20000, 1),
    (1, '20200102', '2020-01-02T11:59:59', 30000, 1),
    (3, '20200102', '2020-01-02T12:00:00', 40000, 1);
"@
    [void]$cmd.ExecuteNonQuery()
    $null = Invoke-CafeTest SHIFT_CLOCK_REQ @{}
    Invoke-CafeTest SHIFT_CLOSE_REQ @{ OrderCount = 42; TotalRevenue = 999999 } INVALID_SHIFT
    $shift = @{ ShiftStart = '2020-01-02T07:00:00'; ShiftEnd = '2020-01-02T12:00:00'
                OrderCount = 42; TotalRevenue = 999999 }
    $morning = Invoke-CafeTest SHIFT_CLOSE_REQ $shift
    $shift.ShiftStart = $shift.ShiftEnd
    Invoke-CafeTest SHIFT_CLOSE_REQ $shift INVALID_SHIFT
    $shift.ShiftEnd = '2020-01-02T18:00:00'
    $afternoon = Invoke-CafeTest SHIFT_CLOSE_REQ $shift
    if (!$morning.Sent -or $morning.OrderCount -ne 2 -or $morning.TotalRevenue -ne 50000 -or
        $afternoon.OrderCount -ne 1 -or $afternoon.TotalRevenue -ne 40000) {
        throw 'Shift used client totals or counted a payment in the wrong shift'
    }
    $session.Role = 'Staff'
    Invoke-CafeTest SHIFT_CLOSE_REQ $shift PERMISSION_DENIED
    'PASS ShiftTotalsAndBoundaries'

    # Two real POS connections to the server handler. Use only loopback, a random port,
    # a temporary certificate and the isolated LocalDB database created above.
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $root 'QuanLyCafe_Nhom8\bin\Release\QuanLyCafe_Nhom8.exe'))
    $program.GetField('_userDal', $flags).SetValue($null, [CafeServer.DAL.UserDAL]::new())
    $password = [guid]::NewGuid().ToString('N')
    $hash = [CafeServer.Services.AuthService]::HashPassword($password)
    $cmd.CommandText = "UPDATE Users SET PasswordHash='$hash', Role=CASE WHEN Username='manager' THEN 'Admin' ELSE 'Staff' END"
    [void]$cmd.ExecuteNonQuery()
    $certDir = Join-Path ([IO.Path]::GetTempPath()) $dbName
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $clients = @()
    $peers = @()
    $oldPort = [Configuration.ConfigurationManager]::AppSettings['ServerPort']
    try {
        $store = $assembly.GetType('CafeServer.Services.LocalCertificateStore')
        $cert = $store.GetMethod('LoadOrCreate').Invoke($null, @($certDir.PSObject.BaseObject))
        $savedPin = $cert.Thumbprint
        $cert.Dispose()
        $cert = $store.GetMethod('LoadOrCreate').Invoke($null, @($certDir.PSObject.BaseObject))
        if (!$savedPin -or $cert.Thumbprint -ne $savedPin) { throw 'Certificate changed after restart' }
        $program.GetField('_serverCertificate', $flags).SetValue($null, $cert)
        $program.GetField('_tlsEnabled', $flags).SetValue($null, $true)
        $accept = $program.GetMethod('HandleClientConnectionAsync', $flags)
        $listener.Start()
        [Configuration.ConfigurationManager]::AppSettings['ServerPort'] = $listener.LocalEndpoint.Port.ToString()
        foreach ($user in 'wrong-pin', 'wrong-host', 'wrong-blank', 'manager', 'cashier') {
            $client = [Activator]::CreateInstance([QuanLyCafe_Nhom8.Services.NetworkClient], $true)
            $clients += $client
            $client.ConfiguredServerIp = '127.0.0.1'
            $client.UseTls = $true
            $client.AllowSelfSignedCert = $true
            $client.ConfiguredTlsTargetHost = 'CafeServer-Nhom8'
            $client.ConfiguredTlsThumbprint = $savedPin
            if ($user -eq 'wrong-pin') { $client.ConfiguredTlsThumbprint = '0' * 40 }
            if ($user -eq 'wrong-host') { $client.ConfiguredTlsTargetHost = 'other.invalid' }
            if ($user -eq 'wrong-blank') {
                # A DNS name does not use the special local IP pin file.
                $client.ConfiguredServerIp = 'localhost'
                $client.ConfiguredTlsThumbprint = ''
            }
            $pending = $listener.AcceptTcpClientAsync()
            $login = $client.LoginAsync($user, $password)
            if (!$pending.Wait(5000)) { throw 'Client did not reach test listener' }
            $peers += $pending.Result
            $null = $accept.Invoke($null, @($pending.Result.PSObject.BaseObject))
            if ($user -like 'wrong-*') {
                try { $null = $login.GetAwaiter().GetResult() }
                catch { if ($_.Exception.GetBaseException() -isnot [IO.IOException]) { throw } }
                if ($client.IsConnected -or !$login.IsFaulted) { throw "TLS accepted $user" }
            } else {
                if (!$login.GetAwaiter().GetResult() -or $client.TransportLabel -ne 'TLS 1.2') {
                    throw "TLS login failed for $user"
                }
                $client.Start()
            }
        }
        'PASS TlsCertificatePersistencePinHostAndLogin'
        $a, $b = $clients[-2], $clients[-1]
        $pong = $a.SendRequestAsync([Protocol.MsgType]::PING, $null, 3000).GetAwaiter().GetResult()
        if ($pong.Type -ne [Protocol.MsgType]::PONG -or $null -eq $a.LastHeartbeatMs) { throw 'PING timed out or lost heartbeat' }
        'PASS PingAndHeartbeat'

        $session.Role = 'Admin'
        $null = Invoke-CafeTest ADD_ITEM_REQ @{ TableId = 1; ProductId = 1; Quantity = 2 }
        $lines = Invoke-CafeTest GET_BILL_DETAILS_REQ @{TableId = 1}
        $billId = $lines[0].BillId
        $payment = @{ TableId = 1; BillId = $billId; ExpectedItems = @($lines[0]); PaymentMethod = 'Cash' }
        Invoke-CafeTest CHECKOUT_REQ @{ TableId = 1 } INVALID_CHECKOUT
        Invoke-CafeTest CHECKOUT_REQ $payment BILL_CHANGED
        $null = Invoke-CafeTest SEND_KITCHEN_REQ @{TableId = 1}
        $lines[0].Quantity = 1
        Invoke-CafeTest CHECKOUT_REQ $payment BILL_CHANGED
        $lines[0].Quantity = 2
        $lines[0].UnitPrice = 5000
        Invoke-CafeTest CHECKOUT_REQ $payment BILL_CHANGED
        $lines[0].UnitPrice = 25000
        'PASS RejectMissingDraftOrChangedCheckout'

        $billA = $a.GetBillDetailsByTableAsync(1).GetAwaiter().GetResult()
        $billB = $b.GetBillDetailsByTableAsync(1).GetAwaiter().GetResult()
        $payA = $a.CheckoutTableAsync(1, 'Bàn 1', 10, 'Cash', $billA)
        $payB = $b.CheckoutTableAsync(1, 'Bàn 1', 10, 'Cash', $billB)
        $paid = 0
        foreach ($task in $payA, $payB) {
            try {
                $result = $task.GetAwaiter().GetResult()
                if (!$result.IsSuccess -or $result.FinalAmount -ne 45000) { throw 'Wrong checkout total' }
                $paid++
            } catch {
                if ($_.Exception.GetBaseException().ErrorCode -notin 'BILL_CHANGED', 'TABLE_BUSY') { throw }
            }
        }
        if ($paid -ne 1 -or (Read-Scalar "SELECT COUNT(*) FROM Bills WHERE BillId=$billId AND Status=1 AND TotalAmount=45000") -ne 1 -or
            (Read-Scalar 'SELECT Status FROM Tables WHERE TableId=1') -ne 'Trống') { throw 'Concurrent checkout failed' }
        $null = Invoke-CafeTest ADD_ITEM_REQ @{TableId=1; ProductId=1; Quantity=2}
        $null = Invoke-CafeTest SEND_KITCHEN_REQ @{TableId=1}
        Invoke-CafeTest CHECKOUT_REQ $payment BILL_CHANGED
        if ((Read-Scalar "SELECT COUNT(*) FROM Bills WHERE TableId=1 AND Status=0 AND BillId<>$billId AND TotalAmount=50000") -ne 1) {
            throw 'Old payment closed the next bill'
        }
        'PASS TwoClientsOneCheckoutAndStaleRetry'

        $cmd.CommandText = 'UPDATE Products SET Price=25001 WHERE ProductId=1'
        [void]$cmd.ExecuteNonQuery()
        $null = Invoke-CafeTest ADD_ITEM_REQ @{TableId=3; ProductId=1; Quantity=1}
        $null = Invoke-CafeTest SEND_KITCHEN_REQ @{TableId=3}
        $saleBill = $b.GetBillDetailsByTableAsync(3).GetAwaiter().GetResult()
        $saleId = $saleBill.Rows[0]['BillId']
        $charged = $b.CheckoutTableAsync(3, 'Bàn 3', 50, 'Cash', $saleBill).GetAwaiter().GetResult()
        if ($charged.FinalAmount -ne 12501 -or (Read-Scalar "SELECT TotalAmount FROM Bills WHERE BillId=$saleId") -ne 12501) {
            throw 'Rounding after discount differs from the amount stored in SQL'
        }
        'PASS DiscountRoundedToWholeDong'

        $tx.ClientTxId = [Guid]::NewGuid().ToString()
        $sale = [Newtonsoft.Json.JsonConvert]::DeserializeObject(($tx | ConvertTo-Json -Depth 5), [Protocol.OfflineBillSyncDTO])
        $syncA = $a.SyncOfflineTransactionAsync($sale)
        $syncB = $b.SyncOfflineTransactionAsync($sale)
        $ackA = $syncA.GetAwaiter().GetResult()
        $ackB = $syncB.GetAwaiter().GetResult()
        if ($ackA.IsDuplicate -eq $ackB.IsDuplicate -or $ackA.ServerBillId -ne $ackB.ServerBillId -or
            (Read-Scalar "SELECT COUNT(*) FROM Bills WHERE ClientTxId='$($sale.ClientTxId)' AND Status=1") -ne 1) {
            throw 'Two sync requests created duplicate sales'
        }
        'PASS ConcurrentOfflineReplay'
    }
    finally {
        foreach ($client in $clients) { $client.Stop() }
        foreach ($peer in $peers) { $peer.Close() }
        $listener.Stop()
        [Configuration.ConfigurationManager]::AppSettings['ServerPort'] = $oldPort
        if ($cert) { $cert.Dispose() }
        if (Test-Path -LiteralPath $certDir) {
            $keyFile = Join-Path $certDir 'server.pfx.dpapi'
            if (Test-Path -LiteralPath $keyFile) { Remove-Item -LiteralPath $keyFile }
            Remove-Item -LiteralPath $certDir
        }
    }
}
finally {
    if ($db) { $db.Dispose() }
    $admin.CommandText = "DROP DATABASE [$dbName]"
    [void]$admin.ExecuteNonQuery()
    $master.Dispose()
}
