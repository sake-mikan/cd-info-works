#!/usr/bin/perl
# CD Info Works: can an ordinary macOS user read an audio CD? / 管理者権限なしで音楽CDを読めるかの確認
#
# Read-only. It never writes to the disc or changes a setting, needs no sudo, sends nothing, and saves no file.
# 読み取り専用です。CDや設定を変えず、sudoも使わず、通信もファイル保存もしません。
#
# Run / 実行:  perl cd-check.pl
use strict;
use warnings;
use Digest::SHA qw(sha256_hex);
use Fcntl qw(O_RDONLY O_NONBLOCK);
use Time::HiRes qw(time);

# From Apple's IOCDMediaBSDClient.h (64-bit layouts): _IOWR('d', 96, dk_cd_read_t) and _IOWR('d', 100, dk_cd_read_toc_t).
use constant { DKIOCCDREAD => 0xC0206460, DKIOCCDREADTOC => 0xC0186464 };
# From IOCDTypes.h: the parts of a sector to return, and their sizes in bytes.
use constant { AREA_USER => 0x10, AREA_C2 => 0x02, AREA_Q => 0x04, TYPE_CDDA => 0x01 };
use constant { AUDIO => 2352, C2 => 294, Q => 16 };

$| = 1;
my %result;

sub note { printf "%-22s %s\n", "$_[0]:", $_[1] }

sub outcome {
    my ($name, $ok, $detail) = @_;
    $result{$name} = $ok;
    note($name, ($ok ? 'OK' : 'FAILED') . (defined $detail && length $detail ? " - $detail" : ''));
    return $ok;
}

sub command_output {
    my @command = @_;
    open(my $pipe, '-|', @command) or return '';
    local $/;
    my $text = <$pipe>;
    close $pipe;
    return defined $text ? $text : '';
}

# A private, writable buffer and its address, for the pointer inside the request.
sub new_buffer {
    my $buffer = "\0" x $_[0];
    substr($buffer, 0, 1) = "\0";
    return \$buffer;
}
sub address_of { return unpack('Q', pack('P', ${ $_[0] })) }

sub read_toc {
    my ($device) = @_;
    my $buffer = new_buffer(4096);
    # format 2 (full TOC), times as MSF, reserved[5], session 0, reserved[6], length, pointer
    my $request = pack('C C x5 C x6 S Q', 2, 1, 0, 4096, address_of($buffer));
    ioctl($device, DKIOCCDREADTOC, $request) or return (undef, "$!");
    return ($$buffer, '');
}

sub parse_toc {
    my ($toc) = @_;
    my $length = unpack('n', $toc) + 2;
    $length = length $toc if $length > length $toc;
    my (%start, %data, $leadout);
    for (my $at = 4; $at + 11 <= $length; $at += 11) {
        my ($session, $flags, $tno, $point, $m, $s, $f, $zero, $pm, $ps, $pf) = unpack('C11', substr($toc, $at, 11));
        next unless $session == 1 && ($flags >> 4) == 1;
        my $lba = ($pm * 60 + $ps) * 75 + $pf - 150;
        if ($point >= 1 && $point <= 99) { $start{$point} = $lba; $data{$point} = $flags & 4 ? 1 : 0 }
        elsif ($point == 0xA2) { $leadout = $lba }
    }
    return (\%start, \%data, $leadout);
}

# The offset counts whole sectors of the requested size.
sub read_sectors {
    my ($device, $lba, $count, $area, $size) = @_;
    my $bytes = $count * $size;
    my $buffer = new_buffer($bytes);
    my $request = pack('Q C C x10 L Q', $lba * $size, $area, TYPE_CDDA, $bytes, address_of($buffer));
    ioctl($device, DKIOCCDREAD, $request) or return (undef, "$!");
    my $actual = unpack('x20 L', $request);
    return (undef, "only $actual of $bytes bytes") if $actual != $bytes;
    return ($$buffer, '');
}

sub find_disc {
    my %found;
    $found{$1} = 1 while command_output('/usr/sbin/ioreg', '-r', '-c', 'IOCDMedia', '-d', '1') =~ /"BSD Name" = "(disk\d+)"/g;
    return sort keys %found;
}

sub check_audio {
    my ($device, $start, $data, $leadout) = @_;
    my ($track) = grep { !$data->{$_} } sort { $a <=> $b } keys %$start;
    return outcome('Audio read', 0, 'no audio track') unless defined $track;
    my ($next) = grep { $_ > $start->{$track} } sort { $a <=> $b } values(%$start), $leadout;
    my $sectors = $next - $start->{$track} < 1500 ? $next - $start->{$track} : 1500; # up to 20 seconds
    my @hash;
    for my $pass (1, 2) {
        my $sha = Digest::SHA->new(256);
        my $begun = time;
        for (my $done = 0; $done < $sectors; $done += 24) {
            my $count = $sectors - $done < 24 ? $sectors - $done : 24;
            my ($audio, $error) = read_sectors($device, $start->{$track} + $done, $count, AREA_USER, AUDIO);
            return outcome('Audio read', 0, "pass $pass, sector $done: $error") unless defined $audio;
            $sha->add($audio);
        }
        push @hash, $sha->hexdigest;
        note("  pass $pass", sprintf('%d sectors in %.1f s, SHA-256 %s', $sectors, time - $begun, substr($hash[-1], 0, 16)));
    }
    outcome('Audio read', 1, "track $track");
    outcome('Same audio twice', $hash[0] eq $hash[1]);

    my $lba = $start->{$track} + int($sectors / 2);
    my ($plain) = read_sectors($device, $lba, 1, AREA_USER, AUDIO);
    my ($c2, $c2_error) = read_sectors($device, $lba, 1, AREA_USER | AREA_C2, AUDIO + C2);
    outcome('C2 error flags', defined $c2, defined $c2
        ? (defined $plain && substr($c2, 0, AUDIO) eq $plain ? 'same audio' : 'audio differs') : $c2_error);
    my ($q, $q_error) = read_sectors($device, $lba, 1, AREA_USER | AREA_Q, AUDIO + Q);
    outcome('Subchannel Q', defined $q, defined $q ? unpack('H*', substr($q, AUDIO, Q)) : $q_error);
}

# macOS also shows an audio CD as a folder of AIFF files. That could be a fallback, so see whether it can be read.
sub check_mounted_files {
    my ($disk) = @_;
    my ($folder) = command_output('/sbin/mount') =~ m{^/dev/\Q$disk\E on (.+) \(cddafs}m;
    return note('Mounted as files', 'no') unless defined $folder;
    opendir(my $directory, $folder) or return outcome('Mounted files', 0, "list: $!");
    my @tracks = sort grep { /\.aiff?$/i } readdir $directory;
    closedir $directory;
    return outcome('Mounted files', 0, 'no AIFF files') unless @tracks;
    open(my $file, '<:raw', "$folder/$tracks[0]") or return outcome('Mounted files', 0, "open: $!");
    my $got = read($file, my $head, 65536);
    my $error = "$!";
    close $file;
    return outcome('Mounted files', 0, "read: $error") unless $got;
    outcome('Mounted files', substr($head, 0, 4) eq 'FORM', scalar(@tracks) . ' files'); # names are not shown
}

sub main {
    print "CD Info Works - Mac CD check 1\n\n";
    if ($^O ne 'darwin') { print "This check is for macOS. / macOS用です。\n"; return 2 }
    if ($> == 0) { print "Please run it without sudo. / sudoを付けずに実行してください。\n"; return 2 }
    if (length(pack('P', '')) != 8) { print "This needs a 64-bit Mac. / 64ビットのMacが必要です。\n"; return 2 }

    for (['macOS', '/usr/bin/sw_vers', '-productVersion'], ['Mac model', '/usr/sbin/sysctl', '-n', 'hw.model'],
         ['Processor', '/usr/bin/uname', '-m']) {
        my ($label, @command) = @$_;
        my $text = command_output(@command);
        chomp $text;
        note($label, $text);
    }
    note('Perl', sprintf '%vd', $^V);
    # Maker, model and firmware of the drive. This list has no serial number.
    for (split /\n/, command_output('/usr/bin/drutil', 'list')) { note('Drive', $_) if /^\s*\d+\s/ }

    my @disks = find_disc();
    if (!@disks) {
        print "\nNo CD was found. Insert an audio CD, wait until it appears in the Finder, and run this again.\n",
            "CDが見つかりません。音楽CDを入れ、Finderに表示されてから、もう一度実行してください。\n";
        return 1;
    }
    my $disk = $disks[0];
    my $path = "/dev/r$disk";
    print "\n";
    if (my @stat = stat $path) {
        my $owner = $stat[4] == $> ? 'you' : $stat[4] == 0 ? 'root' : 'another user';
        my $group = getgrgid($stat[5]);
        note('Device', sprintf '%s, mode %04o, owner %s, group %s', $path, $stat[2] & 07777, $owner, defined $group ? $group : $stat[5]);
    }
    my $opened = sysopen(my $device, $path, O_RDONLY | O_NONBLOCK);
    my $open_error = $opened ? '' : "$!";
    if (outcome('Open without admin', $opened, $open_error)) {
        my ($toc, $error) = read_toc($device);
        if (outcome('Table of contents', defined $toc, $error)) {
            my ($start, $data, $leadout) = parse_toc($toc);
            my @numbers = sort { $a <=> $b } keys %$start;
            if (@numbers && defined $leadout) {
                note('  tracks', scalar(@numbers) . ' (' . scalar(grep { $data->{$_} } @numbers) . ' data)');
                note('  starts', join ' ', (map { $start->{$_} } @numbers), "end $leadout");
                check_audio($device, $start, $data, $leadout);
            }
            else { outcome('Audio read', 0, 'the table of contents could not be understood: ' . unpack('H*', substr($toc, 0, 64))) }
        }
        close $device;
    }
    check_mounted_files($disk);

    my $works = $result{'Audio read'} && $result{'Same audio twice'};
    print "\n", $works ? "RESULT: this Mac can read audio CDs without administrator rights.\n結果: 管理者権限なしで音楽CDを読めました。\n"
        : "RESULT: reading did not fully work. That is useful to know too.\n結果: 一部を読めませんでした。この結果も役に立ちます。\n";
    print "\nPlease paste everything above into the GitHub issue. The \"starts\" line can identify which CD you used.\n",
        "上の表示をすべてGitHubのIssueに貼ってください。「starts」の行からは、使ったCDがわかることがあります。\n";
    return $works ? 0 : 1;
}

exit main() unless caller;
1;
